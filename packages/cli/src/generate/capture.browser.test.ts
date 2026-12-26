// Capture through `bindSteps` on a real chromium page: what Playwright's own outline and mask
// make of form fields, frames and the values the session typed.
import { chromium, type Browser } from '@playwright/test';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { bind, step } from './binding.harness.testing.js';
import { PageCapture } from './capture.js';
import type { FixtureRoute } from './fixtureApp.testing.js';

/** The colour Playwright paints over a masked element by default. */
const MASK_RGB = [255, 0, 255];

const routes: Readonly<Record<string, FixtureRoute>> = {
  '/': `<!doctype html>
<html lang="en">
  <head><title>Fixture</title></head>
  <body style="margin:0">
    <h1>Settings</h1>
    <label>Email <input id="email" value="alice@corp.example" /></label>
    <label>Notes <textarea>AREA-canary</textarea></label>
    <label>Country <select><option selected>SELECT-canary</option><option>France</option></select></label>
    <div role="textbox" aria-label="Editor" contenteditable="true">EDIT-canary</div>
    <div role="combobox" aria-label="Picker" aria-expanded="false">COMBO-canary</div>
    <label>Query <input type="search" value="SEARCH-canary" /></label>
    <label>Amount <input type="number" value="918273645" /></label>
    <label>Name <input id="name" /></label>
    <button type="button"
      onclick="document.getElementById('status').textContent = 'Saved ' + document.getElementById('name').value">Save</button>
    <p id="status" role="status" style="height:20px"></p>
    <a href="/">Hello TYPED-canary</a>
    <iframe title="Widget" src="/frame" width="300" height="60"></iframe>
  </body>
</html>`,
  '/case': `<!doctype html>
<html lang="en">
  <body>
    <h1>Invite LATER-canary</h1>
    <h2>Key SETUP-canary</h2>
    <h2>Last search FREETEXT-canary</h2>
    <h2>Welcome SIGNIN-canary</h2>
    <label>Name <input /></label>
    <button type="button">Save</button>
  </body>
</html>`,
  '/frame': `<!doctype html>
<html lang="en"><body style="margin:0"><label>Inner <input value="FRAME-canary" /></label></body></html>`,
};

let browser: Browser;

beforeAll(async () => {
  browser = await chromium.launch();
});

afterAll(async () => {
  await browser.close();
});

describe('capture on a real page', () => {
  it('keeps_values_of_later_and_never_run_steps_out_of_an_earlier_outline', async () => {
    const capture = new PageCapture({
      a11y_snapshot: true,
      screenshot: false,
      max_files: 20,
      max_screenshots: 10,
    });
    const bound = await bind(
      browser,
      routes,
      [
        step(1, 'Open /case'),
        step(2, 'Click the Save button'),
        step(3, 'Type "SETUP-canary" into the Password field'),
        step(4, 'Type "LATER-canary" into the Name field'),
        step(5, 'Type "FREETEXT-canary" into the Name field', 'The results are saved for later'),
        step(6, 'Sign in with password "SIGNIN-canary"'),
      ],
      { capture },
    );

    expect(bound.map((entry) => entry.state)).toEqual([
      'not_applicable',
      'bound',
      'not_applicable',
      'bound',
      'unbound',
      'unbound',
    ]);
    const outcome = capture.outcome(new Set([2]));
    const text = outcome.files.map((file) => file.bytes.toString('utf8')).join('\n');
    expect(text).toContain('"name":"Save"');
    expect(text).not.toContain('canary');
  }, 60_000);

  it('writes an outline without field values and a screenshot with every field covered', async () => {
    const capture = new PageCapture({
      a11y_snapshot: true,
      screenshot: true,
      max_files: 20,
      max_screenshots: 10,
    });
    const covered: number[][] = [];
    const bound = await bind(
      browser,
      routes,
      [step(1, 'Type "TYPED-canary" into the Name field'), step(2, 'Click the Save button')],
      {
        capture,
        inspect: async (page) => {
          // The colour at the middle of each field in the first screenshot.
          const shot = capture
            .outcome(new Set([1]))
            .files.find((file) => file.kind === 'screenshot');
          const points = await Promise.all(
            [
              page.locator('#email'),
              page.locator('textarea'),
              page.locator('select'),
              page.locator('[role="textbox"]'),
              page.locator('[role="combobox"]'),
              page.locator('[type="search"]'),
              page.locator('[type="number"]'),
              page.locator('#name'),
              page.frameLocator('iframe').locator('input'),
            ].map(async (field) => {
              const box = (await field.boundingBox())!;
              return [box.x + box.width / 2, box.y + box.height / 2] as const;
            }),
          );
          const viewer = await page.context().newPage();
          // Read in the browser: it decodes the PNG, and this package has no DOM types.
          covered.push(
            ...(await viewer.evaluate<number[][]>(`(async () => {
              const image = new Image();
              image.src = 'data:image/png;base64,${shot!.bytes.toString('base64')}';
              await image.decode();
              const canvas = document.createElement('canvas');
              canvas.width = image.width;
              canvas.height = image.height;
              const context = canvas.getContext('2d');
              context.drawImage(image, 0, 0);
              return ${JSON.stringify(points)}.map(([x, y]) =>
                [...context.getImageData(x, y, 1, 1).data.slice(0, 3)]);
            })()`)),
          );
        },
      },
    );

    expect(bound.map((entry) => entry.state)).toEqual(['bound', 'bound']);
    expect(covered).toEqual(Array.from({ length: 9 }, () => MASK_RGB));
    const outcome = capture.outcome(new Set([1, 2]));
    expect(outcome.unavailable).toBe(0);
    const outlines = outcome.files.filter((file) => file.kind === 'a11y_snapshot');
    // Filling a field changes only its value, which is dropped: both steps saw one state.
    expect(outlines.map((file) => file.stepNos)).toEqual([[1, 2]]);
    const text = outlines.map((file) => file.bytes.toString('utf8')).join('\n');
    expect(text).toContain('"name":"Save"');
    expect(text).toContain('"name":"Email"');
    for (const secret of ['canary', 'alice@corp.example', '918273645']) {
      expect(text).not.toContain(secret);
    }
  }, 60_000);
});
