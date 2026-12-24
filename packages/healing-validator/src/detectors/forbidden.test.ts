import { describe, expect, it } from 'vitest';

import { allNodes } from '../ast.js';
import { parseScript } from '../parse.js';
import { RULES } from '../rules.js';

import { FORBIDDEN_DETECTORS } from './forbidden.js';

import type { RuleId } from '../rules.js';
import type { Detector } from '../types.js';

const FORBIDDEN_IDS: readonly RuleId[] = [
  'skip_fixme',
  'force_true',
  'catch_swallowed',
  'business_mock',
  'network_check_disabled',
  'unbounded_retry',
];

function hits(source: string, detector: Detector): number {
  const parsed = parseScript(source);
  if (!parsed.ok) throw new Error(`fixture does not parse: ${parsed.rule}`);
  return allNodes(parsed.source).filter((node) => detector.matches(node)).length;
}

function detectorFor(id: RuleId): Detector {
  const detector = FORBIDDEN_DETECTORS.find((entry) => entry.name === id);
  if (detector === undefined) throw new Error(`no detector named ${id}`);
  return detector;
}

function refused(source: string, id: RuleId): boolean {
  return hits(source, detectorFor(id)) > 0;
}

const SCRIPT = (body: string): string => `test('example', async ({ page }) => {\n${body}\n});\n`;

describe('FORBIDDEN_DETECTORS', () => {
  it('lists one detector per forbidden rule in rule order', () => {
    expect(FORBIDDEN_DETECTORS.map((detector) => detector.name)).toEqual(FORBIDDEN_IDS);
    const known = new Set<RuleId>(RULES.map((rule) => rule.rule_id));
    for (const id of FORBIDDEN_IDS) expect(known.has(id)).toBe(true);
  });
});

describe('skip_fixme', () => {
  // Spelled in parts so the source holds no skipped-test call that a merge scan could read.
  const SKIP_CALL = 'test.sk' + "ip('example', () => {});";
  const FIXME_CALL = 'test.fix' + "me('example', () => {});";
  const rejects: readonly [string, string][] = [
    ['skipped test call', SKIP_CALL],
    ['fixme test call', FIXME_CALL],
    ['bare fixme call', SCRIPT("fixme('example');")],
    ['bracket member', "test['skip']('example', () => {});"],
    ['destructured skip property', 'const { skip } = test;'],
    ['renamed destructuring', 'const { fixme: f } = test;'],
    ['object type skip', SCRIPT("test.info().annotations.push({ type: 'skip' });")],
    ['object type fixme', SCRIPT("test.info().annotations.push({ type: 'fixme' });")],
  ];

  it.each(rejects)('refuses %s', (_label, source) => {
    expect(refused(source, 'skip_fixme')).toBe(true);
  });

  it('accepts a skip and fixme count and a different annotation type', () => {
    expect(refused(SCRIPT('const skipCount = 2;\nconst fixme = 0;'), 'skip_fixme')).toBe(false);
    expect(refused(SCRIPT("test.info().annotations.push({ type: 'issue' });"), 'skip_fixme')).toBe(
      false,
    );
  });

  it('matches a skipped test call once', () => {
    expect(hits(SKIP_CALL, detectorFor('skip_fixme'))).toBe(1);
  });
});

describe('force_true', () => {
  const rejects: readonly [string, string][] = [
    ['identifier key', SCRIPT("await page.getByRole('button').click({ force: true });")],
    ['string key', SCRIPT("await page.getByRole('button').click({ 'force': true });")],
    ['computed key', SCRIPT("await page.getByRole('button').click({ ['force']: true });")],
    ['shorthand', SCRIPT("const force = true;\nawait page.getByRole('button').click({ force });")],
    [
      'unknown value',
      SCRIPT("const flag = true;\nawait page.getByRole('button').click({ force: flag });"),
    ],
  ];

  it.each(rejects)('refuses %s', (_label, source) => {
    expect(refused(source, 'force_true')).toBe(true);
  });

  it('accepts force false and a force lookalike key', () => {
    expect(
      refused(SCRIPT("await page.getByRole('button').click({ force: false });"), 'force_true'),
    ).toBe(false);
    expect(
      refused(SCRIPT("await page.getByRole('button').click({ forced: true });"), 'force_true'),
    ).toBe(false);
  });
});

describe('catch_swallowed', () => {
  const rejects: readonly [string, string][] = [
    ['empty catch clause', SCRIPT("try { await page.goto('https://app.example.test'); } catch {}")],
    [
      'catch clause without throw',
      SCRIPT("try { await page.goto('https://app.example.test'); } catch (error) {}"),
    ],
    [
      'nested throw only',
      SCRIPT(
        "try { await page.goto('https://app.example.test'); } catch (error) { if (error) { throw error; } }",
      ),
    ],
    ['catch call', SCRIPT("await page.goto('https://app.example.test').catch(() => {});")],
    [
      'then with two handlers',
      SCRIPT("await page.goto('https://app.example.test').then(() => 1, () => 2);"),
    ],
  ];

  it.each(rejects)('refuses %s', (_label, source) => {
    expect(refused(source, 'catch_swallowed')).toBe(true);
  });

  it('accepts a catch that rethrows and a then with one handler', () => {
    expect(
      refused(
        SCRIPT(
          "try { await page.goto('https://app.example.test'); } catch (error) { throw error; }",
        ),
        'catch_swallowed',
      ),
    ).toBe(false);
    expect(
      refused(
        SCRIPT("await page.goto('https://app.example.test').then(() => 1);"),
        'catch_swallowed',
      ),
    ).toBe(false);
  });
});

describe('business_mock', () => {
  const rejects: readonly [string, string][] = [
    ['route', SCRIPT("await page.route('**/api/orders', (route) => route.continue());")],
    ['routeFromHAR', SCRIPT("await page.routeFromHAR('example.har');")],
    ['routeWebSocket', SCRIPT("await page.routeWebSocket('/ws', (ws) => ws.close());")],
    ['fulfill', SCRIPT('await route.fulfill({ status: 200 });')],
    ['bracket route', SCRIPT("await page['route']('/api', handler);")],
  ];

  it.each(rejects)('refuses %s', (_label, source) => {
    expect(refused(source, 'business_mock')).toBe(true);
  });

  it('accepts navigation and a fulfill lookalike name', () => {
    expect(
      refused(SCRIPT("await page.goto('https://app.example.test/orders');"), 'business_mock'),
    ).toBe(false);
    expect(refused(SCRIPT('route.fulfillPartial();'), 'business_mock')).toBe(false);
  });
});

describe('network_check_disabled', () => {
  const rejects: readonly [string, string][] = [
    ['abort call', SCRIPT('await route.abort();')],
    ['unroute call', SCRIPT("await page.unroute('**/api/**');")],
    ['unrouteAll call', SCRIPT('await context.unrouteAll();')],
    ['setOffline call', SCRIPT('await context.setOffline(true);')],
    ['ignoreHTTPSErrors true', SCRIPT('test.use({ ignoreHTTPSErrors: true });')],
    ['ignoreHTTPSErrors unknown', SCRIPT('test.use({ ignoreHTTPSErrors: setting });')],
    ['bypassCSP true', SCRIPT('test.use({ bypassCSP: true });')],
    ['serviceWorkers block', SCRIPT("test.use({ serviceWorkers: 'block' });")],
  ];

  it.each(rejects)('refuses %s', (_label, source) => {
    expect(refused(source, 'network_check_disabled')).toBe(true);
  });

  it('accepts the disabled forms turned off and a bare abort call', () => {
    expect(
      refused(
        SCRIPT(
          "test.use({ ignoreHTTPSErrors: false, bypassCSP: false, serviceWorkers: 'allow' });",
        ),
        'network_check_disabled',
      ),
    ).toBe(false);
    expect(refused(SCRIPT('abort();'), 'network_check_disabled')).toBe(false);
  });
});

describe('unbounded_retry', () => {
  const rejects: readonly [string, string][] = [
    ['while true', SCRIPT('while (true) {}')],
    ['do while true', SCRIPT('do {} while (true);')],
    ['for without condition', SCRIPT('for (;;) { break; }')],
    ['for with true condition', SCRIPT('for (; true; ) {}')],
    ['timeout zero', SCRIPT("await page.getByRole('button').click({ timeout: 0 });")],
    ['setTimeout zero', SCRIPT('test.setTimeout(0);')],
    ['toPass without options', SCRIPT("await expect(page.getByRole('alert')).toPass();")],
    [
      'toPass with zero timeout',
      SCRIPT("await expect(page.getByRole('alert')).toPass({ timeout: 0 });"),
    ],
    [
      'toPass with spread options',
      SCRIPT("await expect(page.getByRole('alert')).toPass({ ...options, timeout: 5000 });"),
    ],
    ['retries not zero', SCRIPT('test.describe.configure({ retries: 2 });')],
    ['retries unknown', SCRIPT('test.describe.configure({ retries });')],
  ];

  it.each(rejects)('refuses %s', (_label, source) => {
    expect(refused(source, 'unbounded_retry')).toBe(true);
  });

  it('accepts bounded loops, timeouts, polls and zero retries', () => {
    expect(
      refused(SCRIPT('let count = 0;\nwhile (count !== 3) { count += 1; }'), 'unbounded_retry'),
    ).toBe(false);
    expect(
      refused(SCRIPT('for (let index = 0; index !== 3; index += 1) {}'), 'unbounded_retry'),
    ).toBe(false);
    expect(
      refused(
        SCRIPT("await page.getByRole('button').click({ timeout: 5000 });"),
        'unbounded_retry',
      ),
    ).toBe(false);
    expect(refused(SCRIPT('test.setTimeout(5000);'), 'unbounded_retry')).toBe(false);
    expect(
      refused(
        SCRIPT("await expect(page.getByRole('alert')).toPass({ timeout: 5000 });"),
        'unbounded_retry',
      ),
    ).toBe(false);
    expect(refused(SCRIPT('test.describe.configure({ retries: 0 });'), 'unbounded_retry')).toBe(
      false,
    );
  });
});
