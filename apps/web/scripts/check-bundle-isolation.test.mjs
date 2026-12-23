import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { after, describe, test } from 'node:test';

import { checkIsolation } from './check-bundle-isolation.mjs';

const CUSTOMER_WORDS = 'Publish the authoring suite revision';
const CONSOLE_WORDS = 'Publish a new platform settings revision';
const POLICY = "script-src 'self'; style-src 'nonce-{nonce}'; frame-ancestors 'none'";
const WEB_STATS = 'dist/browser-stats.json';
const CONSOLE_STATS = 'projects/console/dist/browser-stats.json';
const WEB_MAIN = 'dist/browser/en/main.js';
const CONSOLE_MAIN = 'projects/console/dist/browser/en/main.js';

const roots = [];
after(() => roots.forEach((root) => rmSync(root, { recursive: true, force: true })));

const catalogue = (id, words) =>
  `<trans-unit id="${id}"><source>${words}</source><target state="translated">${words} (vi)</target></trans-unit>`;
const stats = (...inputs) =>
  JSON.stringify({
    outputs: {
      'main.js': { inputs: Object.fromEntries(inputs.map((i) => [i, { bytesInOutput: 1 }])) },
    },
  });
const script = (words) => `const a="${words}",b="${words} (vi)";`;

/** A clean pair of builds, with `changes` replacing or removing (`null`) files. */
function build(changes = {}) {
  const root = mkdtempSync(join(tmpdir(), 'isolation-'));
  roots.push(root);
  const files = {
    'src/locale/messages.vi.xlf': catalogue('authoring.publish', CUSTOMER_WORDS),
    'projects/console/src/locale/messages.vi.xlf': catalogue('console.publish', CONSOLE_WORDS),
    [WEB_MAIN]: script(CUSTOMER_WORDS),
    [CONSOLE_MAIN]: script(CONSOLE_WORDS),
    'projects/console/dist/browser/en/index.html': '<script src="main.js"></script>',
    'projects/console/dist/browser/csp-template.txt': POLICY,
    [WEB_STATS]: stats('src/main.ts'),
    [CONSOLE_STATS]: stats('projects/console/src/main.ts', 'src/app/shared/theme/theme.ts'),
    ...changes,
  };
  for (const [path, content] of Object.entries(files)) {
    if (content === null) continue;
    mkdirSync(dirname(join(root, path)), { recursive: true });
    writeFileSync(join(root, path), content);
  }
  return root;
}

const problems = (changes) => checkIsolation(build(changes)).join('\n');

describe('bundle isolation', () => {
  test('passes two separate builds', () => {
    assert.equal(problems(), '');
  });

  for (const [name, path, content, expected] of [
    [
      'an operator route in the customer bundle',
      WEB_MAIN,
      `${script(CUSTOMER_WORDS)}fetch("/internal/operator/session")`,
      /internal/,
    ],
    [
      'operator wording in the customer bundle',
      WEB_MAIN,
      script(CUSTOMER_WORDS) + script(CONSOLE_WORDS),
      /platform settings revision/,
    ],
    [
      'console source in the customer build',
      WEB_STATS,
      stats('projects/console/src/app/app.ts'),
      /customer bundle compiles in projects/,
    ],
    [
      'a customer route in the console bundle',
      CONSOLE_MAIN,
      `${script(CONSOLE_WORDS)}path:"orgs/:orgId"`,
      /orgId/,
    ],
    [
      'customer wording in the console bundle',
      CONSOLE_MAIN,
      script(CONSOLE_WORDS) + script(CUSTOMER_WORDS),
      /authoring suite revision/,
    ],
    [
      'a customer feature in the console build',
      CONSOLE_STATS,
      stats('src/app/features/runs/runs.page.ts'),
      /console bundle compiles in src\/app\/features/,
    ],
    [
      'an inline script on the console',
      'projects/console/dist/browser/en/index.html',
      '<script>go()</script>',
      /inline script/,
    ],
    [
      'a console build without its policy',
      'projects/console/dist/browser/csp-template.txt',
      null,
      /frame-ancestors/,
    ],
  ]) {
    test(`fails on ${name}`, () => {
      assert.match(problems({ [path]: content }), expected);
    });
  }

  for (const [name, path, content, expected] of [
    ['the console wording is nowhere in the console', CONSOLE_MAIN, 'x', /check is blind/],
    ['a build is missing', CONSOLE_STATS, null, /statsJson/],
  ]) {
    test(`refuses to judge when ${name}`, () => {
      assert.throws(() => checkIsolation(build({ [path]: content })), expected);
    });
  }
});
