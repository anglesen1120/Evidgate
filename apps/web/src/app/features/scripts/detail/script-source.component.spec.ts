import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { ArtifactDataService } from '../../../core/data/artifact-data.service';
import { GeneratedScriptsDataService } from '../../../core/data/generated-scripts-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { ScriptDetailStore } from '../data/script-detail.store';
import { ScriptDialogComponent } from './script-dialog.component';
import { SCRIPT_DIALOG_COPY } from '../view/script-copy';
import {
  SCRIPT_ID,
  SCRIPT_URL,
  inDialog,
  mountScripts,
  pressEscape,
  scriptDetail,
  scriptsData,
  settle,
  sourceOf,
  type ScriptsData,
} from '../view/script-view.testing';

const HOSTILE = [
  'const markup = `<script>window.__pwned = 1;</script><img src=x onerror="window.__pwned = 2">`;',
  'const bidi = "\\u202Eevil";',
  'const zero = "a\\u200Bb\\uFEFFc";',
  'const bell = "\\u0007";',
].join('\n');
const RAW_HOSTILE = HOSTILE.replace('\\u202E', '\u202E')
  .replace('\\u200B', '\u200B')
  .replace('\\uFEFF', '\uFEFF')
  .replace('\\u0007', '\u0007');

describe('ScriptSourceComponent', () => {
  provideLayoutTestStubs();
  let data: ScriptsData;

  beforeEach(() => {
    data = scriptsData();
    data.list.mockResolvedValue({ items: [], next_cursor: null });
    data.read.mockResolvedValue({ script: scriptDetail(SCRIPT_ID), etag: '"3"' });
    data.content.mockResolvedValue(sourceOf(SCRIPT_ID, RAW_HOSTILE, '"3"', 'sha256:hostile'));
  });

  async function openWithSource() {
    const router = await mountScripts(
      data,
      ['authoring:read', 'script:generate'],
      `${SCRIPT_URL}?script=${SCRIPT_ID}`,
    );
    inDialog<HTMLButtonElement>('[data-source-toggle]')?.click();
    await settle(router);
    return router;
  }

  it('renders hostile source as text with visible tokens and creates no element from it', async () => {
    await openWithSource();
    const shown = document.querySelector<HTMLElement>('[data-source-text]');
    expect(shown).not.toBeNull();
    const text = shown?.textContent ?? '';

    expect(text).toContain('<script>window.__pwned = 1;</script>');
    expect(text).toContain('onerror="window.__pwned = 2"');
    expect(text).toContain('⟨U+202E⟩');
    expect(text).toContain('⟨U+200B⟩');
    expect(text).toContain('⟨U+FEFF⟩');
    expect(text).toContain('⟨U+0007⟩');
    expect(text).not.toMatch(/[\u202E\u200B\uFEFF\u0007]/);

    expect(shown?.querySelectorAll('*')).toHaveLength(1);
    expect(shown?.querySelector('code')?.getAttribute('dir')).toBe('ltr');
    expect(shown?.querySelector('script, img, a, [onerror]')).toBeNull();
    expect(Object.getOwnPropertyDescriptor(window, '__pwned')).toBeUndefined();
  });

  it('shows the source hash of the shown text', async () => {
    await openWithSource();
    expect(inDialog('[data-script-dialog]')?.textContent).toContain(SCRIPT_DIALOG_COPY.sourceHash);
    expect(document.querySelector('[data-script-dialog]')?.textContent).toContain('sha256:hostile');
  });

  it('drops the source from the page when the dialog closes and reads it again on open', async () => {
    const router = await openWithSource();
    const sourceText = 'window.__pwned = 1;';
    expect(document.body.textContent).toContain(sourceText);

    pressEscape();
    await settle(router);
    await settle(router);
    expect(inDialog('[data-source-text]')).toBeNull();
    expect(document.body.textContent).not.toContain(sourceText);
    expect(JSON.stringify(history.state)).not.toContain(sourceText);
    expect(JSON.stringify(history.state)).not.toContain('sha256:hostile');

    data.content.mockClear();
    await router.navigateByUrl(`${SCRIPT_URL}?script=${SCRIPT_ID}`);
    await settle(router);
    expect(data.content).not.toHaveBeenCalled();
    expect(document.body.textContent).not.toContain(sourceText);
  });

  it('clears the source text from the dialog store when the dialog is destroyed', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: GeneratedScriptsDataService, useValue: data },
        { provide: ArtifactDataService, useValue: { getDownloadUrl: data.downloadUrl } },
        {
          provide: SessionStore,
          useValue: {
            currentProject: signal({ id: 'p-1', name: 'Storefront' }),
            has: () => true,
            onSessionEnd: () => () => undefined,
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(ScriptDialogComponent);
    fixture.componentRef.setInput('orgId', 'o-1');
    fixture.componentRef.setInput('projectId', 'p-1');
    fixture.componentRef.setInput('scriptId', SCRIPT_ID);
    fixture.componentRef.setInput('testability', null);
    fixture.componentRef.setInput('testabilityStatus', 'ready');
    fixture.componentRef.setInput('testabilityError', null);
    await fixture.whenStable();
    const store = fixture.debugElement.injector.get(ScriptDetailStore);
    await store.showSource();
    expect(store.source()?.text).toContain('window.__pwned');

    store.close();
    expect(store.source()).toBeNull();
    expect(store.sourceStatus()).toBe('closed');

    await store.open('p-1', SCRIPT_ID);
    await store.showSource();
    expect(store.source()?.text).toContain('window.__pwned');
    fixture.destroy();
    expect(store.source()).toBeNull();
    expect(store.sourceStatus()).toBe('closed');
    expect(document.body.textContent).not.toContain('window.__pwned');
  });
});
