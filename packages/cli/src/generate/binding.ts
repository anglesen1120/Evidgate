// Binds every step of a case to the live page of one bounded exploration session. Each step
// is read by pure rules first; only the browser checks and the live action happen here, and
// every refusal becomes one step's closed reason instead of a guess.
import { valueLooksSecret } from '@evidgate/variant';
import type { Locator as PlaywrightLocator } from '@playwright/test';

import { CliError } from '../errors.js';
import { isDestructive } from './destructive.js';
import { candidateGroups, resolveTarget, rolesForAction } from './locators.js';
import { maskTitle, readStep, type Action, type Assertion } from './stepRules.js';
import type {
  BoundStep,
  CaseStep,
  ExplorationCaps,
  ExplorationSession,
  Locator,
  Operation,
  StepReason,
} from './types.js';

export interface StepBindingRecord {
  readonly no: number;
  readonly binding_state: 'bound' | 'unbound' | 'not_applicable';
  readonly reason?: StepReason;
  readonly source: 'rules' | 'none';
  readonly locator?: Locator;
  readonly pre_action_check?: {
    readonly exists: true;
    readonly unique: true;
    readonly visible: true;
    readonly enabled: true;
  };
}

/** The wire record of one step (script-step-binding.v1.json); a bound step always has its locator. */
export function toStepBinding(step: BoundStep): StepBindingRecord {
  if (step.state === 'bound') {
    const withTarget = step.operations.find((operation) => 'target' in operation);
    if (withTarget === undefined || !('target' in withTarget)) {
      throw new CliError(`Bound step ${step.no} has no element operation.`, {
        code: 'exploration_failed',
      });
    }
    return {
      no: step.no,
      binding_state: 'bound',
      source: 'rules',
      locator: withTarget.target,
      pre_action_check: { exists: true, unique: true, visible: true, enabled: true },
    };
  }
  if (step.reason === undefined) {
    throw new CliError(`Step ${step.no} is ${step.state} without a reason.`, {
      code: 'exploration_failed',
    });
  }
  return { no: step.no, binding_state: step.state, reason: step.reason, source: 'none' };
}

interface BindState {
  /** Set after a destructive target was not clicked; later element steps are unreachable. */
  blocked: boolean;
  /** Page URL at which a refused request happened, or null. */
  refusalUrl: string | null;
}

const TRIAL_TIMEOUT_MS = 1500;
const QUOTED_SPAN = /("[^"]*"|“[^”]*”|«[^»]*»|'[^']*')/gu;

function stripQuotes(text: string): string {
  return text.replace(QUOTED_SPAN, ' ');
}

function decoded(component: string): string {
  try {
    return decodeURIComponent(component);
  } catch {
    return component;
  }
}

function pathLooksSecret(path: string): boolean {
  const query = path.split('?')[1] ?? '';
  const parts = [
    path,
    ...query.split('&').flatMap((pair) => pair.split('=').slice(1)),
    ...path.split('/').slice(1),
  ];
  return parts.some((part) => part.length > 0 && valueLooksSecret(decoded(part)));
}

function actionSecrets(action: Action): readonly string[] {
  if (action.kind === 'fill' || action.kind === 'select') {
    return valueLooksSecret(action.value) ? [action.value] : [];
  }
  return [];
}

function assertionSecrets(assertion: Assertion | null): readonly string[] {
  return assertion?.kind === 'fieldValue' && valueLooksSecret(assertion.value)
    ? [assertion.value]
    : [];
}

function notApplicable(
  no: number,
  title: string,
  reason: StepReason,
  operations: readonly Operation[] = [],
): BoundStep {
  return { no, title, state: 'not_applicable', reason, operations };
}

function unbound(no: number, title: string, reason: StepReason): BoundStep {
  return { no, title, state: 'unbound', reason, operations: [] };
}

function classify(
  no: number,
  title: string,
  operations: readonly Operation[],
  assertion: Assertion | null,
): BoundStep {
  const elementOp = operations.find(
    (operation) => 'target' in operation && operation.op !== 'expectHidden',
  );
  if (elementOp !== undefined) return { no, title, state: 'bound', operations };
  if (assertion?.kind === 'absent')
    return notApplicable(no, title, 'assertion_on_absence', operations);
  return notApplicable(no, title, 'navigation_only', operations);
}

type AssertionOutcome =
  | { readonly ok: true; readonly ops: readonly Operation[] }
  | { readonly ok: false; readonly reason: StepReason };

async function bindAssertion(
  session: ExplorationSession,
  assertion: Assertion,
): Promise<AssertionOutcome> {
  switch (assertion.kind) {
    case 'absent':
      return {
        ok: true,
        ops: [{ op: 'expectHidden', target: { strategy: 'text', value: assertion.name } }],
      };
    case 'urlPath': {
      const url = new URL(session.page.url());
      const actual = `${url.pathname}${url.search}`;
      if (actual !== assertion.path) return { ok: false, reason: 'pre_check_failed' };
      return { ok: true, ops: [{ op: 'expectUrl', path: assertion.path }] };
    }
    case 'visible': {
      const groups = candidateGroups(assertion.name, assertion.roles);
      const resolution = await resolveTarget(session.page, groups);
      if (resolution.kind === 'unbound') return { ok: false, reason: resolution.reason };
      return { ok: true, ops: [{ op: 'expectVisible', target: resolution.locator }] };
    }
    case 'fieldValue': {
      const groups = candidateGroups(assertion.name, assertion.roles);
      const resolution = await resolveTarget(session.page, groups);
      if (resolution.kind === 'unbound') return { ok: false, reason: resolution.reason };
      const actual = await resolution.handle.inputValue().catch(() => null);
      if (actual !== assertion.value) return { ok: false, reason: 'pre_check_failed' };
      return {
        ok: true,
        ops: [{ op: 'expectValue', target: resolution.locator, value: assertion.value }],
      };
    }
  }
}

async function checkTarget(handle: PlaywrightLocator, action: Action): Promise<boolean> {
  if (!(await handle.isEnabled())) return false;
  if (action.kind === 'fill' && !(await handle.isEditable())) return false;
  try {
    switch (action.kind) {
      case 'click':
        await handle.click({ trial: true, timeout: TRIAL_TIMEOUT_MS });
        break;
      case 'check':
        await handle.check({ trial: true, timeout: TRIAL_TIMEOUT_MS });
        break;
      case 'uncheck':
        await handle.uncheck({ trial: true, timeout: TRIAL_TIMEOUT_MS });
        break;
      case 'hover':
        await handle.hover({ trial: true, timeout: TRIAL_TIMEOUT_MS });
        break;
      case 'fill':
        await handle.click({ trial: true, timeout: TRIAL_TIMEOUT_MS });
        break;
      case 'select':
        await handle.click({ trial: true, timeout: TRIAL_TIMEOUT_MS });
        break;
    }
  } catch {
    return false;
  }
  return true;
}

async function performAction(handle: PlaywrightLocator, action: Action): Promise<boolean> {
  try {
    switch (action.kind) {
      case 'click':
        await handle.click();
        break;
      case 'check':
        await handle.check();
        break;
      case 'uncheck':
        await handle.uncheck();
        break;
      case 'hover':
        await handle.hover();
        break;
      case 'fill':
        await handle.fill(action.value);
        break;
      case 'select':
        await handle.selectOption(action.value);
        break;
    }
  } catch {
    return false;
  }
  return true;
}

function operationFor(action: Action, target: Locator): Operation {
  switch (action.kind) {
    case 'click':
      return { op: 'click', target };
    case 'check':
      return { op: 'check', target };
    case 'uncheck':
      return { op: 'uncheck', target };
    case 'hover':
      return { op: 'hover', target };
    case 'fill':
      return { op: 'fill', target, value: action.value };
    case 'select':
      return { op: 'select', target, value: action.value };
    case 'goto':
      return { op: 'goto', path: action.path };
  }
}

async function bindGoto(
  session: ExplorationSession,
  step: CaseStep,
  action: Extract<Action, { kind: 'goto' }>,
  assertion: Assertion | null,
  state: BindState,
  title: string,
): Promise<BoundStep> {
  await session.goto(action.path);
  await session.checkpoint();
  state.refusalUrl = session.takeRefusal() ? session.page.url() : null;
  const ops: Operation[] = [{ op: 'goto', path: action.path }];
  if (assertion === null) return classify(step.no, title, ops, null);
  const extra = await bindAssertion(session, assertion);
  if (!extra.ok) return unbound(step.no, title, extra.reason);
  return classify(step.no, title, [...ops, ...extra.ops], assertion);
}

async function bindElementAction(
  session: ExplorationSession,
  step: CaseStep,
  action: Exclude<Action, { kind: 'goto' }>,
  assertion: Assertion | null,
  state: BindState,
  title: string,
): Promise<BoundStep> {
  const groups = candidateGroups(action.target.name, rolesForAction(action.kind, action.target));
  const resolution = await resolveTarget(session.page, groups);
  if (resolution.kind === 'unbound') {
    const refused = resolution.reason === 'no_candidate' && state.refusalUrl === session.page.url();
    return unbound(step.no, title, refused ? 'origin_refused' : resolution.reason);
  }
  const handle = resolution.handle;
  if (!(await checkTarget(handle, action))) return unbound(step.no, title, 'pre_check_failed');

  if (action.kind === 'fill' && (await handle.getAttribute('type')) === 'password') {
    return notApplicable(step.no, maskTitle(step.action, [action.value]), 'data_setup');
  }
  if (action.kind === 'click' && isDestructive(action.target.name, stripQuotes(step.action))) {
    state.blocked = true;
    if (step.expected.trim().length > 0) return unbound(step.no, title, 'element_not_reached');
    return {
      no: step.no,
      title,
      state: 'bound',
      operations: [operationFor(action, resolution.locator)],
    };
  }
  if (!(await performAction(handle, action))) return unbound(step.no, title, 'pre_check_failed');
  await session.checkpoint();
  if (session.takeRefusal()) state.refusalUrl = session.page.url();
  const actionOps: Operation[] = [operationFor(action, resolution.locator)];
  if (assertion === null) return classify(step.no, title, actionOps, null);
  const extra = await bindAssertion(session, assertion);
  if (!extra.ok) return unbound(step.no, title, extra.reason);
  return classify(step.no, title, [...actionOps, ...extra.ops], assertion);
}

async function bindOne(
  session: ExplorationSession,
  step: CaseStep,
  state: BindState,
): Promise<BoundStep> {
  const reading = readStep(step);
  if (reading.kind === 'unreadable') {
    return unbound(step.no, maskTitle(step.action), 'no_candidate');
  }
  const { action, assertion } = reading;
  const secretValues = [...actionSecrets(action), ...assertionSecrets(assertion)];
  const title = maskTitle(step.action, secretValues);
  const secretAction =
    action.kind === 'goto' ? pathLooksSecret(action.path) : actionSecrets(action).length > 0;
  if (secretAction || assertionSecrets(assertion).length > 0) {
    return notApplicable(step.no, title, 'data_setup');
  }
  if (state.blocked && action.kind !== 'goto') {
    return unbound(step.no, title, 'element_not_reached');
  }
  if (action.kind === 'goto') return bindGoto(session, step, action, assertion, state, title);
  return bindElementAction(session, step, action, assertion, state, title);
}

/** Binds every case step in order against the session, starting from the environment's base URL. */
export async function bindSteps(
  session: ExplorationSession,
  steps: readonly CaseStep[],
  caps: ExplorationCaps,
): Promise<BoundStep[]> {
  if (steps.length > caps.steps) {
    throw new CliError(
      `The case has ${steps.length} steps, more than the exploration cap of ${caps.steps}.`,
      {
        code: 'exploration_failed',
      },
    );
  }
  await session.goto('');
  await session.checkpoint();
  const state: BindState = {
    blocked: false,
    refusalUrl: session.takeRefusal() ? session.page.url() : null,
  };
  const bound: BoundStep[] = [];
  for (const step of steps) {
    bound.push(await bindOne(session, step, state));
  }
  return bound;
}
