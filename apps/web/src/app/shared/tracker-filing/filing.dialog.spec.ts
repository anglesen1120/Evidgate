// Filing a failed manual result from its button: focus and announcement per step, focus back on the
// button, nothing sent from a narrow screen, a changed preview confirmed again, and no control when
// there is no connection to file with.
import {
  ApplicationRef,
  Component,
  computed,
  inject,
  provideZonelessChangeDetection,
  signal,
} from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { TrackerIssueCreateResponse, TrackerIssuePreviewDto } from '@evidgate/sdk';
import { vi } from 'vitest';
import { TrackerDataService } from '../../core/data/tracker-data.service';
import { TrackerFilingDataService } from '../../core/data/tracker-filing-data.service';
import { ApiRequestError, type ApiError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { FilingAvailabilityStore } from './filing-availability.store';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import { ManualResultFilingComponent } from './manual-result-filing.component';

@Component({
  imports: [ManualResultFilingComponent],
  providers: [FilingAvailabilityStore],
  template: `
    <h3 id="manual-run-latest-title" tabindex="-1">{{ heading }}</h3>
    <app-manual-result-filing [resultId]="resultId()" (refresh)="refreshed()" />
  `,
})
class Host {
  protected readonly availability = inject(FilingAvailabilityStore);
  readonly heading = 'Latest result';
  readonly resultId = signal<string | null>('r1');
  readonly refreshed = vi.fn();
}

interface Options {
  readonly providers?: readonly ('linear' | 'jira_cloud')[];
  readonly permissions?: readonly string[];
}

function deferred<T>() {
  let resolve: (value: T) => void = () => undefined;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

function failure(over: Partial<ApiError>): ApiRequestError {
  return new ApiRequestError({
    kind: 'network',
    status: 0,
    code: 'x',
    message: 'm',
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
    ...over,
  });
}

function preview(hash = 'h1'): TrackerIssuePreviewDto {
  return {
    provider: 'linear',
    title: 'Checkout fails',
    description: 'Steps',
    evidence_url: 'https://evidgate.test/e',
    content_hash: hash,
  };
}

const LINKED: TrackerIssueCreateResponse = {
  id: 'op-1',
  connection_id: 'c-linear',
  state: 'linked',
  refusal_reason: null,
  issue_key: 'LIN-1',
  tracker_item_id: 'item-1',
  reserved_at: '2026-12-24T10:00:00Z',
  already_filed: false,
};

async function settle(): Promise<void> {
  for (let turn = 0; turn < 4; turn += 1) {
    await TestBed.inject(ApplicationRef).whenStable();
    await new Promise((resolve) => setTimeout(resolve));
  }
}

async function open(options: Options = {}) {
  const granted = options.permissions ?? ['tracker:create_issue', 'project:read'];
  const list = vi.fn<TrackerDataService['listConnections']>().mockResolvedValue({
    items: (options.providers ?? ['linear']).map((provider) => ({
      id: `c-${provider}`,
      provider,
      state: 'active',
      capabilities: { create_issue: true },
      granted_scopes: [],
      created_at: '2026-12-01T00:00:00Z',
    })),
  });
  const data = {
    preview: vi.fn<TrackerFilingDataService['preview']>().mockResolvedValue(preview()),
    create: vi.fn<TrackerFilingDataService['create']>().mockResolvedValue(LINKED),
    read: vi.fn<TrackerFilingDataService['read']>(),
    issueUrl: vi.fn<TrackerFilingDataService['issueUrl']>().mockResolvedValue(null),
  };
  const wide = signal(true);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
      { provide: TrackerDataService, useValue: { listConnections: list } },
      { provide: TrackerFilingDataService, useValue: data },
      {
        provide: NarrowMutationPolicy,
        useValue: { allowsMutation: () => wide(), canMutate: computed(() => wide()) },
      },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => granted.includes(code),
          currentOrg: () => ({ id: 'o1' }),
          currentProject: () => ({ id: 'p1' }),
          onSessionEnd: () => () => undefined,
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(Host);
  const root = fixture.nativeElement as HTMLElement;
  document.body.append(root);
  await settle();
  return { data, list, wide, root, host: fixture.componentInstance };
}

function query(selector: string, root: ParentNode = document.body): HTMLElement {
  const found = root.querySelector<HTMLElement>(selector);
  if (!found) throw new Error(`missing ${selector}`);
  return found;
}

/** What Enter does on a focused native button. */
function activate(element: HTMLElement): void {
  element.focus();
  element.click();
}

const dialog = () => query('app-filing-dialog');
const spoken = () => query('app-live-status', dialog()).textContent.trim();
const primary = () => query('[data-filing-primary]', dialog());

async function pressFileBug(root: HTMLElement): Promise<HTMLElement> {
  const button = query('[data-file-bug]', root);
  activate(button);
  await settle();
  return button;
}

describe('filing a manual result', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
    document.body.innerHTML = '';
  });

  it('walks button, connection, preview, confirm and linked with the keyboard', async () => {
    const env = await open({ providers: ['linear', 'jira_cloud'] });
    const pendingPreview = deferred<TrackerIssuePreviewDto>();
    const pendingCreate = deferred<TrackerIssueCreateResponse>();
    env.data.preview.mockReturnValue(pendingPreview.promise);
    env.data.create.mockReturnValue(pendingCreate.promise);

    const button = await pressFileBug(env.root);
    const first = query('[data-filing-connection]', dialog());
    expect(document.activeElement).toBe(first);
    expect(env.data.preview).not.toHaveBeenCalled();

    activate(first);
    await settle();
    expect(document.activeElement).toBe(query('[data-filing-close]', dialog()));
    expect(spoken()).toBe('Building the preview…');

    pendingPreview.resolve(preview());
    await settle();
    expect(document.activeElement).toBe(query('app-filing-preview', dialog()));
    expect(spoken()).toBe('Preview ready. Nothing has been sent.');
    expect(env.data.create).not.toHaveBeenCalled();

    activate(primary());
    await settle();
    expect(document.activeElement).toBe(primary());
    expect(primary().getAttribute('aria-busy')).toBe('true');
    expect(spoken()).toBe('Sending to Linear…');
    primary().dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await settle();
    expect(document.querySelector('app-filing-dialog')).not.toBeNull();

    pendingCreate.resolve(LINKED);
    await settle();
    expect(document.activeElement).toBe(query('[data-filing-message]', dialog()));
    expect(spoken()).toBe('Bug created: LIN-1');
    expect(dialog().textContent).toContain('The issue in Linear links back to this result.');

    document.activeElement?.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }),
    );
    await settle();
    expect(document.querySelector('app-filing-dialog')).toBeNull();
    expect(document.activeElement).toBe(button);
  });

  it('sends nothing from a narrowed screen and checks with the same key once wide', async () => {
    const env = await open();
    env.data.create.mockRejectedValueOnce(failure({}));
    await pressFileBug(env.root);

    env.wide.set(false);
    await settle();
    expect(primary().getAttribute('aria-disabled')).toBe('true');
    activate(primary());
    await settle();
    expect(env.data.create).not.toHaveBeenCalled();
    expect(dialog().textContent).toContain('Use a wider screen to send.');

    env.wide.set(true);
    await settle();
    activate(primary());
    await settle();
    expect(spoken()).toBe('No answer was received');

    env.wide.set(false);
    await settle();
    expect(primary().getAttribute('aria-disabled')).toBe('true');
    activate(primary());
    await settle();
    expect(env.data.create).toHaveBeenCalledTimes(1);
    expect(dialog().textContent).toContain('No answer was received');

    env.wide.set(true);
    await settle();
    activate(primary());
    await settle();
    expect(env.data.create).toHaveBeenCalledTimes(2);
    expect(env.data.create.mock.calls[1]?.[3]).toBe(env.data.create.mock.calls[0]?.[3]);
    expect(spoken()).toBe('This result is filed as LIN-1.');
  });

  it('describes the disabled primary with the narrow reason for Create and Check again', async () => {
    const env = await open();
    await pressFileBug(env.root);

    env.wide.set(false);
    await settle();
    const create = primary();
    const reason = query('[data-filing-narrow]', dialog());
    expect(create.textContent).toContain('Create bug in');
    expect(create.getAttribute('aria-disabled')).toBe('true');
    expect(reason.id).toBeTruthy();
    expect(create.getAttribute('aria-describedby')).toBe(reason.id);

    env.wide.set(true);
    await settle();
    env.data.create.mockRejectedValueOnce(failure({ kind: 'timeout', status: 0 }));
    activate(primary());
    await settle();
    env.wide.set(false);
    await settle();
    const check = primary();
    expect(check.textContent).toContain('Check again');
    expect(check.getAttribute('aria-disabled')).toBe('true');
    expect(check.getAttribute('aria-describedby')).toBe(query('[data-filing-narrow]', dialog()).id);
    env.wide.set(true);
    await settle();
    expect(primary().getAttribute('aria-describedby')).toBeNull();
  });

  it('keeps focus in the dialog when a throttled status read is retried', async () => {
    const { root, data } = await open();
    const reserved = {
      ...LINKED,
      state: 'reserved',
      issue_key: null,
      tracker_item_id: null,
    } as const;
    data.create.mockResolvedValueOnce(reserved);
    data.read.mockRejectedValueOnce(
      failure({ kind: 'rate_limited', status: 429, retryAfterSeconds: 1 }),
    );
    await pressFileBug(root);
    activate(primary());
    const retry = await vi.waitFor(
      () => {
        const button = query('app-retry-after button', dialog());
        expect(button.hasAttribute('disabled')).toBe(false);
        return button;
      },
      { timeout: 10_000, interval: 100 },
    );
    data.read.mockReturnValueOnce(new Promise(() => undefined));
    activate(retry);
    await settle();
    expect(dialog().contains(document.activeElement)).toBe(true);
    expect(data.read).toHaveBeenCalledTimes(2);
  }, 20_000);

  it('asks for a new confirmation of a preview that changed', async () => {
    const env = await open();
    env.data.create.mockRejectedValueOnce(
      failure({ kind: 'conflict', status: 409, code: 'tracker_preview_changed' }),
    );
    await pressFileBug(env.root);
    env.data.preview.mockResolvedValue(preview('h2'));

    activate(primary());
    await settle();
    expect(env.data.create).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(query('[data-filing-changed]', dialog()));
    expect(spoken()).toContain('The text changed since you last saw it.');

    activate(primary());
    await settle();
    expect(env.data.create.mock.calls[1]?.[2]).toBe('h2');
    expect(env.data.create.mock.calls[1]?.[3]).not.toBe(env.data.create.mock.calls[0]?.[3]);
  });

  it('closes and refreshes on a result that is no longer a failure', async () => {
    const env = await open();
    env.data.preview.mockRejectedValue(
      failure({ kind: 'validation', status: 422, code: 'tracker_source_not_failed' }),
    );
    await pressFileBug(env.root);
    expect(dialog().textContent).toContain('Nothing was filed.');

    activate(primary());
    await settle();
    expect(env.host.refreshed).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(query('#manual-run-latest-title'));
  });

  it.each([
    [['tracker:create_issue', 'project:read'], 'Open Integrations'],
    [['tracker:create_issue'], 'ask someone who can change this project'],
  ])('offers no control without a filing connection (%s)', async (permissions, way) => {
    const env = await open({ providers: [], permissions });

    expect(env.root.textContent).toContain('needs a Jira Cloud or Linear connection');
    expect(env.root.textContent).toContain(way);
    expect(env.root.querySelector('button')).toBeNull();
  });

  it('shows the wider screen sentence and no button on a narrow screen', async () => {
    const env = await open();
    env.wide.set(false);
    await settle();

    expect(env.root.textContent).toContain('Use a wider screen to file this as a bug.');
    expect(env.root.querySelector('[data-file-bug]')).toBeNull();
  });
});
