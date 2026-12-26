// The dialog's page files section, run inside the real list page and dialog.

import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import type { RouterTestingHarness } from '@angular/router/testing';
import type { GeneratedScriptArtifact, GeneratedScriptArtifactList } from '@evidgate/sdk';

import type { PresignedReadOutcome } from '../../../core/http/presigned-read';
import { RUN_FILES_COPY, REASONS } from '../../../shared/run-files/run-files.copy';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SCRIPT_FILE_PROBLEMS, SCRIPT_FILES_COPY } from '../view/script-files.copy';
import {
  OTHER_SCRIPT_ID,
  SCRIPT_ID,
  SCRIPT_URL,
  inDialog,
  mountScripts,
  refusal,
  scriptDetail,
  scriptsData,
  settle,
  type ScriptsData,
} from '../view/script-view.testing';

const PNG = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 0];

function file(id: string, patch: Partial<GeneratedScriptArtifact> = {}): GeneratedScriptArtifact {
  return {
    artifact_id: id,
    kind: 'a11y_snapshot',
    media_type: 'application/vnd.evidgate.a11y-snapshot+json',
    bytes: 2048,
    step_nos: [1, 2],
    created_at: '2026-12-01T00:00:00Z',
    state: 'ready',
    scan_state: 'clean',
    content_gated: false,
    unavailable_reason: null,
    ...patch,
  };
}

const OUTLINE = file('artifact-outline');
const SCREENSHOT = file('artifact-screenshot', { kind: 'screenshot', media_type: 'image/png' });

function read(bytes: ArrayLike<number> | string): PresignedReadOutcome {
  return {
    kind: 'read',
    bytes: typeof bytes === 'string' ? new TextEncoder().encode(bytes) : Uint8Array.from(bytes),
  };
}

function outlineDocument(nodes: readonly object[], truncated = false): string {
  return JSON.stringify({ schema_version: 1, truncated, nodes });
}

function all(selector: string): HTMLElement[] {
  return Array.from(document.querySelectorAll<HTMLElement>(`[data-script-files] ${selector}`));
}

function text(): string {
  return inDialog('[data-script-files]')?.textContent?.replace(/\s+/g, ' ') ?? '';
}

function press(selector: string): void {
  const button = inDialog<HTMLButtonElement>(`[data-script-files] ${selector}`);
  if (!button) throw new Error(`no control ${selector}`);
  button.click();
}

/** A real press focuses the button first; `click()` alone does not. */
function checkAgain(): void {
  inDialog<HTMLButtonElement>('[data-script-files] [data-file-check-again]')?.focus();
  press('[data-file-check-again]');
}

describe('ScriptFilesComponent', () => {
  provideLayoutTestStubs();
  let data: ScriptsData;

  beforeEach(() => {
    data = scriptsData();
    data.list.mockResolvedValue({ items: [], next_cursor: null });
    data.read.mockImplementation((_project, scriptId) =>
      Promise.resolve({ script: scriptDetail(scriptId), etag: '"4"' }),
    );
  });

  function pendingList(): { answer: (value: GeneratedScriptArtifactList) => void } {
    let answer: (value: GeneratedScriptArtifactList) => void = () => undefined;
    data.files.mockReturnValueOnce(
      new Promise((resolve) => {
        answer = resolve;
      }),
    );
    return { answer: (value) => answer(value) };
  }

  function open(scriptId = SCRIPT_ID): Promise<RouterTestingHarness> {
    return mountScripts(data, ['authoring:read'], `${SCRIPT_URL}?script=${scriptId}`);
  }

  it('does not ask for files before the script is on screen', async () => {
    data.read.mockReturnValue(new Promise(() => undefined));
    await open();
    expect(data.files).not.toHaveBeenCalled();
  });

  // A pending read keeps the app unstable, so these two do not await the mount until it answers.
  it('shows loading until the list answers', async () => {
    const list = pendingList();
    const mounting = open();
    await vi.waitFor(() =>
      expect(inDialog('[data-script-files] [data-files-loading]')?.textContent.trim()).toBe(
        SCRIPT_FILES_COPY.loading,
      ),
    );
    expect(inDialog('[data-script-files] h2')).toBeNull();
    expect(text()).not.toContain(SCRIPT_FILES_COPY.empty);
    list.answer({ items: [] });
    await mounting;
  });

  it('says that nothing was stored when the script has no files', async () => {
    await open();
    expect(text()).toContain(SCRIPT_FILES_COPY.empty);
    expect(text()).toContain(SCRIPT_FILES_COPY.emptyText);
  });

  it('offers a retry after a failed list and shows the list it then reads', async () => {
    data.files.mockRejectedValueOnce(refusal('unexpected', 500, { retryable: true }));
    data.files.mockResolvedValue({ items: [OUTLINE] });
    const router = await open();
    press('app-error-pattern button');
    // The retry button goes away; focus must not fall out of the dialog with it.
    expect(document.activeElement).toBe(inDialog('[data-script-files] h3'));
    await settle(router);
    expect(data.files).toHaveBeenCalledTimes(2);
    expect(all('[data-script-file]')).toHaveLength(1);
  });

  it('shows the forbidden state for a refused list', async () => {
    data.files.mockRejectedValue(refusal('forbidden', 403));
    await open();
    expect(inDialog('[data-script-files] app-forbidden-pattern')).not.toBeNull();
  });

  it('groups files by the steps of their page, in served order, and reads no content', async () => {
    data.files.mockResolvedValue({
      items: [OUTLINE, SCREENSHOT, file('artifact-later', { step_nos: [3] })],
    });
    await open();
    expect(all('h4').map((heading) => heading.textContent.trim())).toEqual([
      'Steps 1, 2',
      'Step 3',
    ]);
    expect(all('[data-script-page]').map((page) => page.querySelectorAll('li').length)).toEqual([
      2, 1,
    ]);
    expect(data.downloadUrl).not.toHaveBeenCalled();
  });

  it.each([
    ['gated', { content_gated: true, bytes: null }, RUN_FILES_COPY.gated],
    ['unchecked', { scan_state: 'pending' as const }, SCRIPT_FILES_COPY.unchecked],
    ['unchecked', { scan_state: null }, SCRIPT_FILES_COPY.unchecked],
    [
      'flagged',
      { scan_state: 'flagged' as const, unavailable_reason: 'flagged' as const },
      REASONS.flagged,
    ],
    [
      'deleted',
      { state: 'deleted' as const, content_gated: true, unavailable_reason: 'deleted' as const },
      SCRIPT_FILES_COPY.removed,
    ],
    [
      'deleted',
      { state: 'pending_delete' as const, unavailable_reason: 'deleted' as const },
      SCRIPT_FILES_COPY.removed,
    ],
  ])('withholds a %s file and offers no way to open it (%o)', async (access, patch, words) => {
    data.files.mockResolvedValue({ items: [file('artifact-held', patch)] });
    await open();
    const row = inDialog('[data-script-file]');
    expect(row?.getAttribute('data-access')).toBe(access);
    expect(row?.textContent).toContain(words);
    expect(all('[data-file-show], [data-file-download]')).toHaveLength(0);
  });

  it('reads the list again from a file that waits for the scan', async () => {
    data.files.mockResolvedValueOnce({ items: [file('artifact-new', { scan_state: 'pending' })] });
    data.files.mockResolvedValue({ items: [file('artifact-new')] });
    const router = await open();
    checkAgain();
    await settle(router);
    expect(document.activeElement).toBe(inDialog('[data-file-show]'));
  });

  it('says that a checked file still waits, and leaves the focus on its button', async () => {
    data.files.mockResolvedValue({ items: [file('artifact-new', { scan_state: 'pending' })] });
    const router = await open();
    checkAgain();
    await settle(router);
    expect(data.files).toHaveBeenCalledTimes(2);
    expect(text()).toContain(SCRIPT_FILES_COPY.stillWaiting);
    expect(document.activeElement).toBe(inDialog('[data-file-check-again]'));
  });

  it('keeps the focus on the row of a checked file that came back flagged', async () => {
    data.files.mockResolvedValueOnce({ items: [file('artifact-new', { scan_state: 'pending' })] });
    data.files.mockResolvedValue({
      items: [file('artifact-new', { scan_state: 'flagged', unavailable_reason: 'flagged' })],
    });
    const router = await open();
    checkAgain();
    await settle(router);
    expect(document.activeElement).toBe(inDialog('[data-script-file]'));
    expect(text()).not.toContain(SCRIPT_FILES_COPY.stillWaiting);
  });

  it('calls the accessibility snapshot a page outline', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    await open();
    expect(inDialog('[data-script-file] p')?.textContent).toContain(SCRIPT_FILES_COPY.outlineKind);
  });

  it('keeps the busy button short while a file is prepared', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.downloadUrl.mockReturnValue(new Promise(() => undefined));
    const router = await open();
    press('[data-file-download]');
    router.detectChanges();
    await vi.waitFor(() =>
      expect(inDialog('[data-file-download]')?.textContent.trim()).toBe(
        RUN_FILES_COPY.preparingAction,
      ),
    );
  });

  it('shows the outline as indented text on a press and drops it when hidden', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.readFile.mockResolvedValue(
      read(
        outlineDocument(
          [
            { depth: 0, role: 'main' },
            { depth: 1, role: 'heading', name: 'Sign in', level: 1 },
            { depth: 1, role: 'checkbox', name: 'Remember me', checked: 'mixed', disabled: true },
          ],
          true,
        ),
      ),
    );
    const router = await open();
    press('[data-file-show]');
    await settle(router);

    expect(data.downloadUrl).toHaveBeenCalledExactlyOnceWith(OUTLINE.artifact_id);
    expect(data.readFile.mock.calls[0]?.[0].maxBytes).toBe(262_144);
    expect(inDialog('[data-outline]')?.textContent).toBe(
      '- main\n  - heading "Sign in" [level=1]\n  - checkbox "Remember me" [checked=mixed] [disabled]',
    );
    expect(inDialog('[data-outline-truncated]')?.textContent).toContain(
      SCRIPT_FILES_COPY.truncated,
    );

    press('[data-file-show]');
    await settle(router);
    expect(inDialog('[data-outline]')).toBeNull();
  });

  it('keeps hostile names as quoted text', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.readFile.mockResolvedValue(
      read(
        outlineDocument([
          { depth: 0, role: 'button', name: '<img src=x onerror="alert(1)">' },
          { depth: 0, role: 'link', name: 'safe"\n- button "Delete everything' },
          { depth: 100_000, role: 'text', name: '\u202Egnp.exe' },
        ]),
      ),
    );
    const router = await open();
    press('[data-file-show]');
    await settle(router);

    const lines = inDialog('[data-outline]')?.textContent.split('\n') ?? [];
    expect(lines).toHaveLength(3);
    expect(lines[0]).toBe('- button "<img src=x onerror=\\"alert(1)\\">"');
    expect(lines[1]).toBe('- link "safe\\"\\n- button \\"Delete everything"');
    expect(lines[2]?.length).toBeLessThan(100);
    expect(lines[2]).not.toContain('\u202E');
    expect(all('img')).toHaveLength(0);
  });

  it.each([
    ['not JSON', '<html>'],
    ['another version', JSON.stringify({ schema_version: 2, truncated: false, nodes: [] })],
    ['a node without a role', outlineDocument([{ depth: 0 }])],
  ])('refuses to show an outline that is %s', async (_, body) => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.readFile.mockResolvedValue(read(body));
    const router = await open();
    press('[data-file-show]');
    await settle(router);
    expect(inDialog('[data-outline]')).toBeNull();
    expect(text()).toContain(SCRIPT_FILE_PROBLEMS.invalid.title);
  });

  it('shows the screenshot as a PNG data address', async () => {
    data.files.mockResolvedValue({ items: [SCREENSHOT] });
    data.readFile.mockResolvedValue(read(PNG));
    const router = await open();
    press('[data-file-show]');
    await vi.waitFor(async () => {
      await settle(router);
      expect(inDialog('[data-screenshot]')).not.toBeNull();
    });
    const image = inDialog<HTMLImageElement>('[data-screenshot]');
    expect(image?.getAttribute('src')).toMatch(/^data:image\/png;base64,iVBOR/);
    expect(image?.alt).toContain('Steps 1, 2');
  });

  it('never draws bytes that are not a PNG', async () => {
    data.files.mockResolvedValue({ items: [SCREENSHOT] });
    data.readFile.mockResolvedValue(read('<svg onload="alert(1)"/>'));
    const router = await open();
    press('[data-file-show]');
    await settle(router);
    expect(inDialog('[data-screenshot]')).toBeNull();
    expect(text()).toContain(SCRIPT_FILE_PROBLEMS.invalid.title);
  });

  it.each([
    ['blocked', 'unreadable'],
    ['refused', 'unreadable'],
    ['too-large', 'too-large'],
  ] as const)('keeps the download on offer after a %s read', async (kind, problem) => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.readFile.mockResolvedValue({ kind });
    const router = await open();
    press('[data-file-show]');
    await settle(router);
    expect(text()).toContain(SCRIPT_FILE_PROBLEMS[problem].title);

    press('[data-file-download]');
    await settle(router);
    expect(data.followDownload).toHaveBeenCalledExactlyOnceWith(
      `https://storage.test/${OUTLINE.artifact_id}?sig=x`,
    );
    expect(text()).not.toContain(SCRIPT_FILE_PROBLEMS[problem].title);
  });

  it('says when the browser did not take the download', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.followDownload.mockReturnValue(false);
    const router = await open();
    press('[data-file-download]');
    await settle(router);
    expect(text()).toContain(RUN_FILES_COPY.downloadFailed);
    expect(data.readFile).not.toHaveBeenCalled();
  });

  it('repeats the refused press from the error retry', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.downloadUrl.mockRejectedValueOnce(refusal('unexpected', 500, { retryable: true }));
    data.readFile.mockResolvedValue(read(outlineDocument([{ depth: 0, role: 'main' }])));
    const router = await open();
    press('[data-file-show]');
    await settle(router);
    expect(data.readFile).not.toHaveBeenCalled();

    press('[data-file-error] button');
    expect(document.activeElement).toBe(inDialog('[data-file-show]'));
    await settle(router);
    expect(inDialog('[data-outline]')?.textContent).toBe('- main');
    expect(inDialog('[data-file-error]')).toBeNull();
  });

  it('holds every press and the retry until a named wait has passed', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    data.downloadUrl.mockRejectedValue(
      refusal('rate_limited', 429, { retryable: true, retryAfterSeconds: 30 }),
    );
    const router = await open();
    press('[data-file-download]');
    await settle(router);

    expect(inDialog<HTMLButtonElement>('[data-file-error] button')?.disabled).toBe(true);
    expect(inDialog('[data-file-show]')?.getAttribute('aria-disabled')).toBe('true');
    press('[data-file-show]');
    await settle(router);
    expect(data.downloadUrl).toHaveBeenCalledTimes(1);
  });

  it('drops a list answer that arrives after the dialog changed script', async () => {
    const first = pendingList();
    data.files.mockResolvedValue({ items: [file('artifact-second', { step_nos: [7] })] });
    const mounting = open();
    await vi.waitFor(() => expect(data.files).toHaveBeenCalledTimes(1));
    await TestBed.inject(Router).navigateByUrl(`${SCRIPT_URL}?script=${OTHER_SCRIPT_ID}`);
    const router = await mounting;
    await vi.waitFor(() => expect(data.files.mock.calls[0]?.[2]?.aborted).toBe(true));
    first.answer({ items: [file('artifact-first', { step_nos: [1] })] });
    await settle(router);

    expect(all('h4').map((heading) => heading.textContent.trim())).toEqual(['Step 7']);
  });

  it('drops a file read that ends after the dialog changed script', async () => {
    data.files.mockResolvedValue({ items: [OUTLINE] });
    let finishRead: (outcome: PresignedReadOutcome) => void = () => undefined;
    data.readFile.mockReturnValueOnce(
      new Promise((resolve) => {
        finishRead = resolve;
      }),
    );
    const router = await open();
    press('[data-file-show]');
    await settle(router);
    await router.navigateByUrl(`${SCRIPT_URL}?script=${OTHER_SCRIPT_ID}`);
    await settle(router);
    await vi.waitFor(() => expect(data.readFile.mock.calls[0]?.[0].signal.aborted).toBe(true));
    finishRead(read(outlineDocument([{ depth: 0, role: 'main' }])));
    await settle(router);

    expect(inDialog('[data-outline]')).toBeNull();
    expect(inDialog('[data-file-show]')?.getAttribute('aria-expanded')).toBe('false');
  });
});
