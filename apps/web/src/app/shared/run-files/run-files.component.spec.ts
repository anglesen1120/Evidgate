import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { DownloadUrlResponse, RunArtifact, RunArtifactPage } from '@evidgate/sdk';
import { vi, type Mock } from 'vitest';

import { ArtifactDataService } from '../../core/data/artifact-data.service';
import { ApiRequestError } from '../../core/http/api-error';
import { OPEN_DOWNLOAD } from '../browser/signed-url';
import { apiError } from '../testing/http-data.testing';
import { provideLayoutTestStubs } from '../testing/layout.testing';
import { RunFilesComponent } from './run-files.component';
import { RunFilesHarness } from './run-files.harness';

function file(overrides: Partial<RunArtifact> = {}): RunArtifact {
  return {
    artifact_id: '018f0000-0000-7000-8000-00000000f001',
    kind: 'trace',
    media_type: 'application/zip',
    bytes: 1536,
    state: 'ready',
    sensitivity: 'normal',
    content_gated: false,
    execution_key: 'a'.repeat(64),
    attempt_no: 2,
    created_at: '2026-12-01T10:00:00Z',
    view: 'trace',
    unavailable_reason: null,
    ...overrides,
  };
}

const answer = (view: string | null = 'https://viewer.example.test/#t'): DownloadUrlResponse => ({
  artifact_id: file().artifact_id,
  download_url: 'https://storage.example.test/signed',
  expires_at: '2026-12-01T11:00:00Z',
  view_url: view,
});

describe('RunFilesComponent', () => {
  provideLayoutTestStubs();
  let listRunArtifacts: Mock<ArtifactDataService['listRunArtifacts']>;
  let getDownloadUrl: Mock<ArtifactDataService['getDownloadUrl']>;
  let download: Mock<(url: string) => boolean>;
  let tab: {
    opener: unknown;
    location: { replace: Mock };
    close: Mock;
    document: Document;
  };
  let openWindow: Mock;

  beforeEach(() => {
    listRunArtifacts = vi.fn();
    getDownloadUrl = vi.fn().mockResolvedValue(answer());
    download = vi.fn(() => true);
    tab = {
      opener: window,
      location: { replace: vi.fn() },
      close: vi.fn(),
      document: document.implementation.createHTMLDocument(),
    };
    openWindow = vi
      .spyOn(window, 'open')
      .mockImplementation(() => tab as unknown as Window) as Mock;
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: ArtifactDataService, useValue: { listRunArtifacts, getDownloadUrl } },
        { provide: OPEN_DOWNLOAD, useValue: download },
      ],
    });
  });
  afterEach(() => vi.restoreAllMocks());

  async function show(
    page: Partial<RunArtifactPage>,
    attempt?: { executionKey: string; attemptNo: number },
  ) {
    listRunArtifacts.mockResolvedValue({ items: [], next_cursor: null, ...page });
    const fixture = TestBed.createComponent(RunFilesComponent);
    fixture.componentRef.setInput('runId', 'run-1');
    if (attempt) {
      fixture.componentRef.setInput('executionKey', attempt.executionKey);
      fixture.componentRef.setInput('attemptNo', attempt.attemptNo);
    }
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, RunFilesHarness);
    return { fixture, harness };
  }

  it('offers the viewer the server names, and only a download otherwise', async () => {
    const { harness } = await show({
      items: [
        file(),
        file({ artifact_id: 'report', kind: 'raw_report', view: 'report' }),
        file({ artifact_id: 'shot', kind: 'screenshot', view: null }),
      ],
    });
    expect(await harness.actions(0)).toEqual(['Open trace', 'Download']);
    expect(await harness.actions(1)).toEqual(['Open report', 'Download']);
    expect(await harness.actions(2)).toEqual(['Download']);
  });

  it.each([
    ['not_ready', 'Not available until the upload is finished and checked.'],
    ['rejected', 'The upload checks rejected this file.'],
    ['flagged', 'Withheld because the secret scan flagged this file.'],
    ['deleted', 'This file has been deleted.'],
  ] as const)('offers no action on a %s file and says why', async (reason, words) => {
    const { harness } = await show({ items: [file({ unavailable_reason: reason })] });
    expect(await harness.actions(0)).toEqual([]);
    expect(await harness.accessText(0)).toBe(words);
  });

  it('disables both actions of a gated file, with the reason, and asks for no address', async () => {
    const { harness } = await show({
      items: [file({ content_gated: true, sensitivity: 'sensitive', bytes: null })],
    });
    expect(await harness.disabledActions(0)).toEqual([true, true]);
    expect(await harness.accessText(0)).toContain('artifact:read_sensitive');
    expect(await harness.text()).toContain('Withheld');
    await harness.press(0, 'Download');
    await harness.press(0, 'Open trace');
    expect(getDownloadUrl).not.toHaveBeenCalled();
    expect(openWindow).not.toHaveBeenCalled();
  });

  it('asks for a fresh address on every press', async () => {
    const { harness } = await show({ items: [file()] });
    expect(getDownloadUrl).not.toHaveBeenCalled();
    await harness.press(0, 'Download');
    await harness.press(0, 'Download');
    await harness.press(0, 'Open trace');
    expect(getDownloadUrl).toHaveBeenCalledTimes(3);
    expect(download).toHaveBeenCalledTimes(2);
  });

  it('opens the tab during the press and moves it once the address arrives', async () => {
    let resolve!: (value: DownloadUrlResponse) => void;
    getDownloadUrl.mockReturnValue(new Promise((done) => (resolve = done)));
    const { fixture, harness } = await show({ items: [file()] });
    await harness.press(0, 'Open trace');

    expect(openWindow).toHaveBeenCalledExactlyOnceWith('', '_blank');
    expect(tab.opener).toBeNull();
    expect(tab.location.replace).not.toHaveBeenCalled();
    resolve(answer());
    await fixture.whenStable();
    expect(tab.location.replace).toHaveBeenCalledExactlyOnceWith('https://viewer.example.test/#t');
    expect(tab.close).not.toHaveBeenCalled();
    expect(await harness.html()).not.toContain('viewer.example.test');
  });

  it.each([
    ['Open trace', 'Download', 0],
    ['Download', 'Open trace', 1],
  ] as const)(
    'turns both buttons off while %s is pending, so %s does nothing',
    async (pressed, other, pressedIndex) => {
      let resolve!: (value: DownloadUrlResponse) => void;
      getDownloadUrl.mockReturnValue(new Promise((done) => (resolve = done)));
      const { fixture, harness } = await show({ items: [file()] });
      await harness.press(0, pressed);

      expect(await harness.buttonStates(0)).toEqual(
        [0, 1].map((index) => ({ off: true, busy: index === pressedIndex })),
      );
      expect((await harness.actions(0))[pressedIndex]).toBe('Preparing…');
      await harness.press(0, other);
      expect(getDownloadUrl).toHaveBeenCalledOnce();
      expect(download).not.toHaveBeenCalled();
      expect(openWindow).toHaveBeenCalledTimes(pressed === 'Open trace' ? 1 : 0);

      resolve(answer());
      await fixture.whenStable();
      expect(await harness.actions(0)).toEqual(['Open trace', 'Download']);
      expect(await harness.buttonStates(0)).toEqual([
        { off: false, busy: false },
        { off: false, busy: false },
      ]);
    },
  );

  it.each([
    [undefined, 'h3'],
    [4, 'h4'],
  ] as const)(
    'heads the empty and refused states at the level the host gave (%s)',
    async (level, tag) => {
      for (const forbidden of [false, true]) {
        if (forbidden) {
          listRunArtifacts.mockRejectedValue(new ApiRequestError(apiError('forbidden', 403).error));
        } else {
          listRunArtifacts.mockResolvedValue({ items: [], next_cursor: null });
        }
        const fixture = TestBed.createComponent(RunFilesComponent);
        fixture.componentRef.setInput('runId', 'run-1');
        if (level) fixture.componentRef.setInput('headingLevel', level);
        const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, RunFilesHarness);
        expect(await harness.emptyHeadingLevel()).toBe(tag);
        fixture.destroy();
      }
    },
  );

  it.each([null, 'javascript:alert(1)'])(
    'closes the tab instead of navigating to %s, and keeps the download',
    async (view) => {
      getDownloadUrl.mockResolvedValue(answer(view));
      const { harness } = await show({ items: [file()] });
      await harness.press(0, 'Open trace');
      expect(tab.location.replace).not.toHaveBeenCalled();
      expect(tab.close).toHaveBeenCalledOnce();
      expect(await harness.accessText(0)).toContain('cannot be opened in the browser');
      expect(await harness.disabledActions(0)).toEqual([false, false]);
    },
  );

  it.each(['Open trace', 'Download'])(
    'shows the refusal of %s on its row and follows nothing',
    async (label) => {
      getDownloadUrl.mockRejectedValue(new ApiRequestError(apiError('forbidden', 403).error));
      const { harness } = await show({ items: [file()] });
      await harness.press(0, label);
      expect(await harness.accessText(0)).toContain('forbidden (test)');
      expect(download).not.toHaveBeenCalled();
      expect(tab.location.replace).not.toHaveBeenCalled();
      expect(tab.close).toHaveBeenCalledTimes(label === 'Download' ? 0 : 1);
    },
  );

  it('says the browser blocked the tab and asks for no address', async () => {
    openWindow.mockReturnValue(null);
    const { harness } = await show({ items: [file()] });
    await harness.press(0, 'Open trace');
    expect(await harness.accessText(0)).toContain('blocked the new tab');
    expect(getDownloadUrl).not.toHaveBeenCalled();
  });

  it('reads one attempt’s files with both of its keys', async () => {
    const { harness } = await show({}, { executionKey: 'b'.repeat(64), attemptNo: 3 });
    expect(await harness.text()).toContain('No file was stored for this attempt.');
    expect(listRunArtifacts).toHaveBeenCalledExactlyOnceWith(
      'run-1',
      { limit: 20, execution_key: 'b'.repeat(64), attempt_no: 3 },
      expect.any(AbortSignal),
    );
  });

  it('reads the next page by the cursor the server gave', async () => {
    const { harness } = await show({ items: [file()], next_cursor: 'after-1' });
    expect(await harness.rowCount()).toBe(1);
    await harness.nextPage();
    expect(listRunArtifacts).toHaveBeenLastCalledWith(
      'run-1',
      { limit: 20, cursor: 'after-1' },
      expect.any(AbortSignal),
    );
  });

  it('shows a refused list and reads it again on retry', async () => {
    const failure = new ApiRequestError({
      ...apiError('unexpected', 500).error,
      retryable: true,
    });
    listRunArtifacts.mockRejectedValueOnce(failure);
    const { harness } = await show({ items: [file()] });
    expect(await harness.text()).toContain('unexpected (test)');
    await harness.retryList();
    expect(await harness.rowCount()).toBe(1);
  });
});
