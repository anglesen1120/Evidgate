import { chromium, type Browser, type Page } from '@playwright/test';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';
import { loadPackagedContractSchemas } from '../packagedSchemas.js';
import { bindSteps, toStepBinding } from './binding.js';
import { startFixtureApp, type FixtureRoute } from './fixtureApp.testing.js';
import type { BoundStep, CaseStep, ExplorationCaps, ExplorationSession } from './types.js';

let browser: Browser;

beforeAll(async () => {
  browser = await chromium.launch();
});

afterAll(async () => {
  await browser.close();
});

const CAPS: ExplorationCaps = { pages: 10, steps: 20, seconds: 60, dom_bytes: 1_000_000 };
const schemas = loadPackagedContractSchemas();

/** Minimal ExplorationSession over a plain chromium page and the fixture app origin. */
class TestSession implements ExplorationSession {
  readonly page: Page;
  private readonly origin: string;
  readonly gotoPaths: string[] = [];
  refused = false;

  constructor(page: Page, origin: string) {
    this.page = page;
    this.origin = origin;
  }

  async goto(path: string): Promise<void> {
    this.gotoPaths.push(path);
    await this.page.goto(`${this.origin}${path}`);
  }

  async checkpoint(): Promise<void> {
    await this.page.waitForLoadState('load');
  }

  takeRefusal(): boolean {
    const value = this.refused;
    this.refused = false;
    return value;
  }

  remainingMs(): number {
    return 60_000;
  }

  withinDeadline<T>(work: () => Promise<T>): Promise<T> {
    return work();
  }

  async close(): Promise<void> {}
}

interface RunOptions {
  readonly refused?: boolean;
  readonly inspect?: (page: Page, bound: BoundStep[]) => Promise<void>;
}

async function run(
  routes: Readonly<Record<string, FixtureRoute>>,
  steps: readonly CaseStep[],
  options: RunOptions = {},
): Promise<{ bound: BoundStep[]; seen: string[] }> {
  const app = await startFixtureApp(routes);
  const context = await browser.newContext();
  const page = await context.newPage();
  const session = new TestSession(page, app.origin);
  if (options.refused === true) session.refused = true;
  try {
    const bound = await bindSteps(session, steps, CAPS);
    await options.inspect?.(page, bound);
    return { bound, seen: app.seen.filter((url) => url !== '/favicon.ico') };
  } finally {
    await context.close();
    await app.close();
  }
}

function step(no: number, action: string, expected = ''): CaseStep {
  return { no, action, expected };
}

function expectSchemaValid(record: unknown): void {
  expect(schemas.validateParsed('script-step-binding.v1', record).errors).toEqual([]);
}

describe('bindSteps browser binding', () => {
  it('binds a click that navigates and a following step with a visible assertion', async () => {
    const routes = {
      '/': '<a href="/next">Next</a>',
      '/next': '<h1>Welcome</h1><button>Done</button>',
    };
    const { bound } = await run(routes, [
      step(1, 'Click the Next link'),
      step(2, 'Click the Done button', 'The "Welcome" heading is visible'),
    ]);
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Click the Next link',
      state: 'bound',
      operations: [{ op: 'click', target: { strategy: 'role', value: 'link', name: 'Next' } }],
    });
    expect(bound[1]?.state).toBe('bound');
    expect(bound[1]?.operations[0]).toEqual({
      op: 'click',
      target: { strategy: 'role', value: 'button', name: 'Done' },
    });
    expect(bound[1]?.operations[1]).toEqual({
      op: 'expectVisible',
      target: { strategy: 'role', value: 'heading', name: 'Welcome' },
    });
    for (const item of bound) {
      const record = toStepBinding(item);
      expectSchemaValid(record);
      expect(record.source).toBe('rules');
      expect(record.pre_action_check).toEqual({
        exists: true,
        unique: true,
        visible: true,
        enabled: true,
      });
    }
    expect(toStepBinding(bound[0]!)).toEqual({
      no: 1,
      binding_state: 'bound',
      source: 'rules',
      locator: { strategy: 'role', value: 'link', name: 'Next' },
      pre_action_check: { exists: true, unique: true, visible: true, enabled: true },
    });
  });

  it('turns two equal buttons into ambiguous_match and never picks the first', async () => {
    const routes = { '/': '<button>Save</button><button>Save</button>' };
    const { bound } = await run(routes, [step(1, 'Click the Save button')]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'ambiguous_match', operations: [] });
    const record = toStepBinding(bound[0]!);
    expect(record).toEqual({
      no: 1,
      binding_state: 'unbound',
      reason: 'ambiguous_match',
      source: 'none',
    });
    expectSchemaValid(record);
  });

  it('treats a role-less name matching a button and a link as ambiguous', async () => {
    const routes = {
      '/': '<button>Go</button><a href="/elsewhere">Go</a>',
      '/elsewhere': '<p>moved</p>',
    };
    const { bound } = await run(routes, [step(1, 'Click "Go"')]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'ambiguous_match' });
  });

  it('reports a hidden-only target as pre_check_failed', async () => {
    const routes = {
      '/': '<button style="display:none">Hidden action</button><span style="display:none">Gone label</span>',
    };
    const { bound } = await run(routes, [
      step(1, 'Click the Hidden action button'),
      step(2, 'Click "Gone label"'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
    expect(bound[1]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
  });

  it('reports a disabled target as pre_check_failed', async () => {
    const routes = { '/': '<button disabled>Locked</button>' };
    const { bound } = await run(routes, [step(1, 'Click the Locked button')]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
  });

  it('reports a target behind a modal overlay as pre_check_failed', async () => {
    const routes = {
      '/': '<div style="position:fixed;inset:0;z-index:99;background:rgba(0,0,0,.4)"></div><button>Under overlay</button>',
    };
    const { bound } = await run(routes, [step(1, 'Click the Under overlay button')]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
  }, 30_000);

  it('reports a missing element as no_candidate', async () => {
    const routes = { '/': '<p>empty page</p>' };
    const { bound } = await run(routes, [step(1, 'Click the Nowhere button')]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'no_candidate', operations: [] });
  });

  it('reports origin_refused when a refusal was taken and the target is missing', async () => {
    const routes = { '/': '<p>blocked</p>' };
    const { bound } = await run(routes, [step(1, 'Click the Blocked button')], { refused: true });
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'origin_refused' });
  });

  it('rejects a case with more steps than the exploration cap without opening a page', async () => {
    const app = await startFixtureApp({ '/': '<p>unused</p>' });
    const context = await browser.newContext();
    const page = await context.newPage();
    const session = new TestSession(page, app.origin);
    try {
      const action = bindSteps(
        session,
        [step(1, 'Click the A button'), step(2, 'Click the B button')],
        {
          ...CAPS,
          steps: 1,
        },
      );
      await expect(action).rejects.toMatchObject({ code: 'exploration_failed' });
      await expect(action).rejects.toBeInstanceOf(CliError);
      expect(session.gotoPaths).toEqual([]);
    } finally {
      await context.close();
      await app.close();
    }
  });
});

describe('bindSteps destructive targets', () => {
  const routes = { '/': '<a href="/danger">Delete account</a><a href="/ok">Save</a>' };

  it('checks but never clicks a destructive link and blocks later element steps', async () => {
    const { bound, seen } = await run(routes, [
      step(1, 'Click the Delete account link'),
      step(2, 'Click the Save link'),
    ]);
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Click the Delete account link',
      state: 'bound',
      operations: [
        { op: 'click', target: { strategy: 'role', value: 'link', name: 'Delete account' } },
      ],
    });
    expect(bound[1]).toMatchObject({
      state: 'unbound',
      reason: 'element_not_reached',
      operations: [],
    });
    expect(seen).not.toContain('/danger');
    expect(seen).not.toContain('/ok');
  });

  it('marks a destructive target with an expected result as unbound element_not_reached', async () => {
    const { bound, seen } = await run(routes, [
      step(1, 'Click the Delete account link', 'The "Deleted" message is visible'),
    ]);
    expect(bound[0]).toMatchObject({
      state: 'unbound',
      reason: 'element_not_reached',
      operations: [],
    });
    expect(seen).not.toContain('/danger');
  });

  it('does not cascade a non-destructive unbound step into later steps', async () => {
    const { bound, seen } = await run(routes, [
      step(1, 'Click the Missing link'),
      step(2, 'Click the Save link'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'no_candidate' });
    expect(bound[1]).toMatchObject({ state: 'bound' });
    expect(seen).toContain('/ok');
  });
});

describe('bindSteps secret values', () => {
  const routes = {
    '/': '<form><input type="password" aria-label="Password"><input aria-label="Email" type="text"></form>',
  };

  it('never types into a password field and masks the value in the title', async () => {
    const { bound } = await run(routes, [step(1, 'Type "hunter2" into the Password field')], {
      inspect: async (page) => {
        expect(await page.locator('input[type="password"]').inputValue()).toBe('');
      },
    });
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Type "[redacted]" into the Password field',
      state: 'not_applicable',
      reason: 'data_setup',
      operations: [],
    });
  });

  it('never types or emits a secret-shaped value', async () => {
    const secret = 'a'.repeat(40);
    const { bound } = await run(routes, [step(1, `Type "${secret}" into the Email field`)], {
      inspect: async (page) => {
        expect(await page.locator('input[aria-label="Email"]').inputValue()).toBe('');
      },
    });
    expect(bound[0]).toMatchObject({
      state: 'not_applicable',
      reason: 'data_setup',
      operations: [],
    });
    expect(JSON.stringify(bound[0])).not.toContain(secret);
    expect(bound[0]?.title).toContain('[redacted]');
  });

  it('masks secret path and query forms in an unquoted step title', async () => {
    const token = 'a'.repeat(32);
    const routes = { '/reset': '<p>reset</p>' };
    const { bound } = await run(routes, [
      step(1, 'Go to /reset?key=hunter2'),
      step(2, `Open /reset/${token}`),
    ]);
    expect(bound[0]).toMatchObject({
      title: 'Go to /reset?key=[redacted]',
      state: 'not_applicable',
      reason: 'data_setup',
      operations: [],
    });
    expect(bound[1]).toMatchObject({
      title: 'Open /reset/[redacted]',
      state: 'not_applicable',
      reason: 'data_setup',
      operations: [],
    });
    expect(JSON.stringify(bound)).not.toContain('hunter2');
    expect(JSON.stringify(bound)).not.toContain(token);
  });
});

describe('bindSteps enabled check on visible-only targets', () => {
  it('refuses a disabled element named only by a visible assertion', async () => {
    const routes = { '/': '<p>home</p>', '/locked': '<button disabled>Submit</button>' };
    const { bound } = await run(routes, [
      step(1, 'Open /locked', 'The "Submit" button is visible'),
    ]);
    expect(bound[0]).toMatchObject({
      state: 'unbound',
      reason: 'pre_check_failed',
      operations: [],
    });
  });

  it('accepts an enabled element named only by a visible assertion', async () => {
    const routes = { '/': '<p>home</p>', '/open': '<button>Submit</button>' };
    const { bound } = await run(routes, [step(1, 'Open /open', 'The "Submit" button is visible')]);
    expect(bound[0]?.state).toBe('bound');
    expect(toStepBinding(bound[0]!).pre_action_check?.enabled).toBe(true);
  });
});

describe('bindSteps navigation and assertions', () => {
  it('classifies pure navigation as navigation_only with the goto operation', async () => {
    const routes = { '/': '<p>home</p>', '/help': '<p>help</p>' };
    const { bound, seen } = await run(routes, [step(1, 'Open /help')]);
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Open /help',
      state: 'not_applicable',
      reason: 'navigation_only',
      operations: [{ op: 'goto', path: '/help' }],
    });
    expect(seen).toContain('/help');
  });

  it('classifies an absence-only assertion as assertion_on_absence with a text expectHidden', async () => {
    const routes = { '/': '<p>home</p>', '/help': '<p>help</p>' };
    const { bound } = await run(routes, [
      step(1, 'Open /help', 'The "Error" banner is not visible'),
    ]);
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Open /help',
      state: 'not_applicable',
      reason: 'assertion_on_absence',
      operations: [
        { op: 'goto', path: '/help' },
        { op: 'expectHidden', target: { strategy: 'text', value: 'Error' } },
      ],
    });
  });

  it('binds a goto step with a visible assertion through the expectVisible operation', async () => {
    const routes = { '/': '<p>home</p>', '/home': '<h1>Welcome</h1>' };
    const { bound } = await run(routes, [
      step(1, 'Open /home', 'The "Welcome" heading is visible'),
    ]);
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Open /home',
      state: 'bound',
      operations: [
        { op: 'goto', path: '/home' },
        { op: 'expectVisible', target: { strategy: 'role', value: 'heading', name: 'Welcome' } },
      ],
    });
  });

  it('binds a click with a matching URL assertion and refuses a mismatched path', async () => {
    const routes = { '/': '<a href="/next">Continue</a>', '/next': '<p>next</p>' };
    const { bound } = await run(routes, [
      step(1, 'Click the Continue link', 'The URL is /next'),
      step(2, 'Open /', 'The URL is /elsewhere'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'bound' });
    expect(bound[0]?.operations[1]).toEqual({ op: 'expectUrl', path: '/next' });
    expect(bound[1]).toMatchObject({
      state: 'unbound',
      reason: 'pre_check_failed',
      operations: [],
    });
  });

  it('binds a fill with a matching field value assertion and refuses a mismatch', async () => {
    const routes = { '/': '<input aria-label="Email" type="text">' };
    const { bound } = await run(routes, [
      step(1, 'Type "alice" into the Email field', 'The Email field has value "alice"'),
      step(2, 'Type "bob" into the Email field', 'The Email field has value "carol"'),
    ]);
    expect(bound[0]?.state).toBe('bound');
    expect(bound[0]?.operations[1]).toEqual({
      op: 'expectValue',
      target: { strategy: 'role', value: 'textbox', name: 'Email' },
      value: 'alice',
    });
    expect(bound[1]).toMatchObject({
      state: 'unbound',
      reason: 'pre_check_failed',
      operations: [],
    });
  });

  it('fails an absence assertion when a matching element is visible', async () => {
    const routes = { '/': '<p>home</p>', '/help': '<h1>Error</h1>' };
    const { bound } = await run(routes, [
      step(1, 'Open /help', 'The "Error" heading is not visible'),
    ]);
    expect(bound[0]).toMatchObject({
      state: 'unbound',
      reason: 'pre_check_failed',
      operations: [],
    });
  });

  it('emits the element kind the step names for an absent element', async () => {
    const routes = { '/': '<p>home</p>', '/help': '<p>help</p>' };
    const { bound } = await run(routes, [
      step(1, 'Open /help', 'The "Error" heading is not visible'),
      step(2, 'Open /help', 'The "Error" message is not visible'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'not_applicable', reason: 'assertion_on_absence' });
    expect(bound[0]?.operations[1]).toEqual({
      op: 'expectHidden',
      target: { strategy: 'role', value: 'heading', name: 'Error' },
    });
    expect(bound[1]?.operations[1]).toEqual({
      op: 'expectHidden',
      target: { strategy: 'text', value: 'Error' },
    });
  });

  it('compares the live URL including its hash and refuses a secret URL assertion', async () => {
    const routes = { '/': '<p>home</p>', '/next': '<p>next</p>' };
    const { bound } = await run(routes, [
      step(1, 'Open /next#done', 'The URL is /next#done'),
      step(2, 'Open /next#done', 'The URL is /next#other'),
      step(3, 'Open /next', 'The URL is /next?key=hunter2'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'not_applicable', reason: 'navigation_only' });
    expect(bound[0]?.operations[1]).toEqual({ op: 'expectUrl', path: '/next#done' });
    expect(bound[1]).toMatchObject({
      state: 'unbound',
      reason: 'pre_check_failed',
      operations: [],
    });
    expect(bound[2]).toMatchObject({
      state: 'not_applicable',
      reason: 'data_setup',
      operations: [],
    });
    expect(JSON.stringify(bound[2])).not.toContain('hunter2');
  });

  it('reads the expected form in Vietnamese', async () => {
    const routes = { '/': '<button>Lưu</button><p>Đã lưu</p>' };
    const { bound } = await run(routes, [step(1, 'Chọn nút "Lưu"', 'Trang hiển thị "Đã lưu"')]);
    expect(bound[0]?.state).toBe('bound');
    expect(bound[0]?.operations[1]).toEqual({
      op: 'expectVisible',
      target: { strategy: 'text', value: 'Đã lưu' },
    });
  });
});
