// What a run keeps of the pages it bound steps on: how often the browser is asked, what may never
// reach the outline bytes, how states are merged and what a page that cannot be captured costs.
import { describe, expect, it } from 'vitest';

import { allowance, fakePage, type FakePage } from './capture.testing.js';
import { FIELD_SELECTOR, PageCapture, fileLimit, openCapture } from './capture.js';
import type { CaptureOutcome } from './captureTypes.js';

const all = (count: number): ReadonlySet<number> =>
  new Set(Array.from({ length: count }, (_, index) => index + 1));

async function steps(capture: PageCapture, page: FakePage, numbers: number[]): Promise<void> {
  for (const no of numbers) await capture.step(page.session, no);
}

function outlineText(outcome: CaptureOutcome): string {
  return outcome.files
    .filter((file) => file.kind === 'a11y_snapshot')
    .map((file) => file.bytes.toString('utf8'))
    .join('\n');
}

describe('page capture', () => {
  it('opens_no_capture_without_an_allowance_or_with_both_kinds_off', () => {
    expect(openCapture(undefined)).toBeUndefined();
    expect(openCapture({ ...allowance, a11y_snapshot: false })).toBeUndefined();
    expect(openCapture(allowance)).toBeDefined();
  });

  it('never_takes_a_screenshot_without_the_screenshot_permission', async () => {
    const page = fakePage();
    const capture = new PageCapture(allowance);
    await steps(capture, page, [1, 2, 3]);

    expect(page.screenshotMasks).toEqual([]);
    expect(capture.outcome(all(3)).files.map((file) => file.kind)).toEqual(['a11y_snapshot']);
  });

  it('keeps_one_file_per_state_with_the_numbers_of_every_step_on_it', async () => {
    const page = fakePage();
    const capture = new PageCapture({ ...allowance, screenshot: true });
    await steps(capture, page, [1]);
    page.yaml = '- heading "Other"';
    await steps(capture, page, [2]);
    page.yaml = '- button "Save"';
    await steps(capture, page, [3]);

    const outcome = capture.outcome(all(3));
    expect(outcome.files.map((file) => [file.kind, file.stepNos])).toEqual([
      ['a11y_snapshot', [1, 3]],
      ['a11y_snapshot', [2]],
      ['screenshot', [1, 3]],
      ['screenshot', [2]],
    ]);
    expect(page.screenshotMasks).toHaveLength(2);
    expect(JSON.parse(outcome.files[0]!.bytes.toString('utf8'))).toMatchObject({ scope: 'page' });
  });

  it('merges_two_states_whose_screenshots_are_the_same_bytes', async () => {
    const page = fakePage();
    page.pixels = 'identical';
    const capture = new PageCapture({ ...allowance, a11y_snapshot: false, screenshot: true });
    await steps(capture, page, [2]);
    page.yaml = '- heading "Other"';
    await steps(capture, page, [1]);

    expect(capture.outcome(all(2)).files.map((file) => [file.kind, file.stepNos])).toEqual([
      ['screenshot', [1, 2]],
    ]);
  });

  it('takes_at_most_ten_screenshots_and_masks_every_frame', async () => {
    const page = fakePage();
    page.frameUrls = ['https://app.example.test/widget'];
    const capture = new PageCapture({ ...allowance, screenshot: true });
    for (let no = 1; no <= 12; no += 1) {
      page.yaml = `- heading "Page ${'i'.repeat(no)}"`;
      await capture.step(page.session, no);
    }

    const outcome = capture.outcome(all(12));
    expect(page.screenshotMasks).toHaveLength(10);
    expect(page.screenshotMasks[0]).toEqual([`main|${FIELD_SELECTOR}`, `frame1|${FIELD_SELECTOR}`]);
    expect(outcome.files.filter((file) => file.kind === 'screenshot')).toHaveLength(10);
    expect(outcome.overLimit).toBe(2);
    expect(outlineText(outcome)).toContain('"scope":"element"');
  });

  // What the builder cannot know, so none of these is claimed here: a secret nobody typed that
  // has no secret shape; a value only a hidden input holds and the page repeats in a name; a
  // field whose value equals its own label (Playwright prints no value for it); and text someone
  // else typed into a contenteditable element with no textbox role.
  it('keeps_typed_values_query_values_cookie_values_and_field_values_out_of_the_outline', async () => {
    const page = fakePage(
      [
        '- textbox "Search": FIELD-canary',
        '- heading "Results for TYPED-canary"',
        '- link "Order QUERY canary"',
        '- link "Ref RAW%20canary"',
        '- paragraph: PROSE-canary',
        '- button "Session COOKIE/canary"',
        '- button "Raw COOKIE%2Fcanary"',
        '- button "Open FIELD-canary"',
        '- textbox "Name TYPED-canary": x',
        '- heading "Frame FRAMEQ-canary"',
        '- button "Cancel"',
      ].join('\n'),
    );
    page.url = 'https://app.example.test/s?q=QUERY+canary&r=RAW%20canary';
    page.frameUrls = ['https://app.example.test/widget?t=FRAMEQ-canary'];
    page.cookies = ['COOKIE%2Fcanary'];
    const capture = new PageCapture(allowance);
    capture.withhold('TYPED-canary');
    await capture.step(page.session, 1);

    const text = outlineText(capture.outcome(all(1)));
    expect(text).toContain('"name":"Cancel"');
    expect(text).not.toContain('canary');
  });

  it.each([
    ['https://app.example.test/#FRAG%20canary', 'Section FRAG canary'],
    ['https://app.example.test/#FRAG%20canary', 'Section FRAG%20canary'],
    ['https://app.example.test/#/invite?token=HASHQ-canary', 'Join HASHQ-canary'],
    ['https://app.example.test/#access_token=OAUTH+canary&x=1', 'Use OAUTH canary'],
    ['https://app.example.test/#access_token=PAIR-canary&next=/a?b=1', 'Use PAIR-canary'],
  ])('keeps_the_fragment_of_%s_out_of_the_outline_name_%s', async (url, name) => {
    const page = fakePage(`- heading "${name}"\n- button "Cancel"`);
    page.url = url;
    const capture = new PageCapture(allowance);
    await capture.step(page.session, 1);

    const text = outlineText(capture.outcome(all(1)));
    expect(text).toContain('"name":"Cancel"');
    expect(text).not.toContain('canary');
  });

  it('counts_a_page_that_cannot_be_read_and_captures_the_next_one', async () => {
    const page = fakePage();
    const capture = new PageCapture({ ...allowance, screenshot: true });
    page.snapshotError = new Error('PAGE-canary');
    await capture.step(page.session, 1);
    delete page.snapshotError;
    page.screenshotError = new Error('PAGE-canary');
    await capture.step(page.session, 2);
    delete page.screenshotError;
    await capture.step(page.session, 3);

    const outcome = capture.outcome(all(3));
    expect(outcome.unavailable).toBe(2);
    // The failed screenshot of the state is taken again where the state is next seen.
    expect(outcome.files.map((file) => [file.kind, file.stepNos])).toEqual([
      ['a11y_snapshot', [2, 3]],
      ['screenshot', [2, 3]],
    ]);
  });

  it('gives_up_on_a_read_that_never_answers_within_a_share_of_the_session', async () => {
    const page = fakePage();
    page.remaining = 200;
    page.cookiesHang = true;
    const capture = new PageCapture(allowance);
    const startedAt = Date.now();
    await capture.step(page.session, 1);

    expect(Date.now() - startedAt).toBeLessThan(200);
    expect(capture.outcome(all(1))).toEqual({ files: [], unavailable: 1, overLimit: 0 });
  });

  it('asks_the_browser_nothing_once_the_session_has_no_time_left', async () => {
    const page = fakePage();
    page.remaining = 1;
    const capture = new PageCapture({ ...allowance, screenshot: true });
    await capture.step(page.session, 1);

    expect(page.snapshotCalls).toBe(0);
    expect(page.screenshotMasks).toEqual([]);
    expect(capture.outcome(all(1)).unavailable).toBe(1);
  });

  it('discards_what_only_unbound_steps_saw', async () => {
    const page = fakePage();
    const capture = new PageCapture({ ...allowance, screenshot: true });
    await capture.step(page.session, 1);
    page.yaml = '- heading "Other"';
    await capture.step(page.session, 2);
    page.snapshotError = new Error('gone');
    await capture.step(page.session, 3);

    const outcome = capture.outcome(new Set([2]));
    expect(outcome.files.map((file) => file.stepNos)).toEqual([[2], [2]]);
    expect(outcome.unavailable).toBe(0);
  });

  it('never_allows_more_than_twenty_files', () => {
    expect(fileLimit({ ...allowance, max_files: 50 })).toBe(20);
    expect(fileLimit({ ...allowance, max_files: 3 })).toBe(3);
  });
});
