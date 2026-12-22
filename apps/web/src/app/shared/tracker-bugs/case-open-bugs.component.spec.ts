import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { TrackerBugDto, TrackerItemLinkDto } from '@evidgate/sdk';
import { vi, type Mock } from 'vitest';
import catalogue from '../../../../../../contracts/permissions.json';
import { TrackerBugsDataService } from '../../core/data/tracker-bugs-data.service';
import { ApiRequestError, type ApiError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { NarrowMutationPolicy } from '../ui/narrow';
import { provideLayoutTestStubs } from '../testing/layout.testing';
import { CaseOpenBugsComponent } from './case-open-bugs.component';
import { CaseOpenBugsHarness } from './case-open-bugs.testing';
import { BUG_PAGE_SIZE, BUGS_READ, BUGS_WRITE } from './open-bugs.store';

provideLayoutTestStubs();

const bug = (id: string, over: Partial<TrackerBugDto> = {}): TrackerBugDto => ({
  tracker_item_id: id,
  provider: 'jira_cloud',
  key: id.toUpperCase(),
  title: `Title ${id}`,
  url: `https://acme.atlassian.net/browse/${id}`,
  is_open: true,
  ...over,
});
const linkOf = (item: TrackerBugDto): TrackerItemLinkDto => ({
  link_id: `l-${item.tracker_item_id}`,
  bug: item,
});

function refusal(kind: ApiError['kind'], reason?: string, retryable = false): ApiRequestError {
  return new ApiRequestError({
    kind,
    status: 0,
    code: 'x',
    message: 'm',
    requestId: null,
    retryable,
    details: reason ? [{ reason }] : [],
    retryAfterSeconds: null,
  });
}

interface Data {
  listBugs: Mock;
  listLinks: Mock;
  createLink: Mock;
  deleteLink: Mock;
}

interface Options {
  readonly permissions?: readonly string[];
  readonly wide?: boolean;
  readonly linked?: readonly TrackerItemLinkDto[];
  readonly hasMore?: boolean;
}

let fixture: ComponentFixture<CaseOpenBugsComponent>;
let view: CaseOpenBugsHarness;
let data: Data;

async function render(options: Options = {}): Promise<void> {
  const linked = options.linked ?? [];
  data = {
    listBugs: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
    listLinks: vi.fn().mockResolvedValue({ items: linked, has_more: options.hasMore ?? false }),
    createLink: vi.fn().mockResolvedValue({ link_id: 'new' }),
    deleteLink: vi.fn().mockResolvedValue(undefined),
  };
  const permissions = options.permissions ?? [BUGS_READ, BUGS_WRITE];
  const wide = options.wide ?? true;
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      { provide: TrackerBugsDataService, useValue: data },
      { provide: SessionStore, useValue: { has: (name: string) => permissions.includes(name) } },
      {
        provide: NarrowMutationPolicy,
        useValue: { canMutate: signal(wide), narrow: signal(!wide), allowsMutation: () => wide },
      },
    ],
  });
  fixture = TestBed.createComponent(CaseOpenBugsComponent);
  fixture.componentRef.setInput('target', { projectId: 'p1', kind: 'manual', caseId: 'c1' });
  document.body.appendChild(fixture.nativeElement as HTMLElement);
  view = await TestbedHarnessEnvironment.harnessForFixture(fixture, CaseOpenBugsHarness);
}

async function showCase(caseId: string): Promise<void> {
  fixture.componentRef.setInput('target', { projectId: 'p1', kind: 'manual', caseId });
  await fixture.whenStable();
}

afterEach(() => {
  fixture?.destroy();
  document.body.innerHTML = '';
});

describe('case open bugs', () => {
  it('pins the permission strings to the catalogue', () => {
    const codes = JSON.stringify(catalogue);
    expect(codes).toContain(`"${BUGS_READ}"`);
    expect(codes).toContain(`"${BUGS_WRITE}"`);
  });

  it('renders nothing and reads nothing without authoring:read', async () => {
    await render({ permissions: [] });
    expect(await view.block()).toBeNull();
    expect(data.listLinks).not.toHaveBeenCalled();
  });

  it('says so when the case has no open bug', async () => {
    await render();
    expect(await view.emptyNote()).not.toBeNull();
    expect(await view.moreNote()).toBeNull();
    expect(data.listLinks).toHaveBeenCalledWith(
      { projectId: 'p1', kind: 'manual', caseId: 'c1' },
      expect.any(AbortSignal),
    );
  });

  it('says it is loading until the links arrive', async () => {
    await render();
    data.listLinks.mockReturnValueOnce(new Promise(() => undefined));
    fixture.componentRef.setInput('target', { projectId: 'p1', kind: 'manual', caseId: 'c2' });
    // A pending read never settles, so the harness, which waits for stability, cannot be used.
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Loading open bugs');
  });

  it('retries a failed load', async () => {
    await render();
    data.listLinks.mockRejectedValueOnce(refusal('unavailable', undefined, true));
    await showCase('c2');
    await view.retry();
    expect(await view.emptyNote()).not.toBeNull();
    expect(data.listLinks).toHaveBeenCalledTimes(3);
  });

  it('shows the refused state when the server forbids the read', async () => {
    await render();
    data.listLinks.mockRejectedValueOnce(refusal('forbidden'));
    await showCase('c2');
    expect(await view.forbidden()).not.toBeNull();
  });

  it('shows only the key without a title, and a link only when the server sends a url', async () => {
    await render({
      linked: [
        linkOf(bug('a-1', { title: null, url: null, is_open: null })),
        linkOf(bug('a-2', { title: 'Broken\u202etotal' })),
      ],
      hasMore: true,
    });
    const first = await (await view.row('A-1')).text();
    expect(first).toContain('A-1');
    expect(first).toContain('Status unknown');
    expect(first).not.toContain('Open');
    expect(await view.rowTitle('A-1')).toBeNull();
    expect(await view.rowLink('A-1')).toBeNull();
    expect(await (await view.rowTitle('A-2'))?.text()).not.toContain('\u202e');
    const anchor = await view.rowLink('A-2');
    expect(await anchor?.getAttribute('target')).toBe('_blank');
    expect(await anchor?.getAttribute('rel')).toBe('noopener noreferrer');
    expect(await anchor?.getAttribute('href')).toBe('https://acme.atlassian.net/browse/a-2');
    expect(await (await view.moreNote())?.text()).toContain('first 2');
  });

  it('offers no changes to a reader, without a narrow-screen note', async () => {
    await render({ permissions: [BUGS_READ], linked: [linkOf(bug('a-1'))] });
    expect(await view.linkButton()).toBeNull();
    expect(await view.unlinkButtons()).toHaveLength(0);
    expect(await view.narrowNote()).toBeNull();
  });

  it('offers no changes on a narrow screen and says why', async () => {
    await render({ wide: false, linked: [linkOf(bug('a-1'))] });
    expect(await view.linkButton()).toBeNull();
    expect(await view.unlinkButtons()).toHaveLength(0);
    expect(await view.narrowNote()).not.toBeNull();
  });

  async function openPicker(items: readonly TrackerBugDto[], cursor: string | null = null) {
    data.listBugs.mockResolvedValue({ items, next_cursor: cursor });
    await view.openPicker();
  }

  it('links a bug from the picker, marking the ones already linked', async () => {
    await render({ linked: [linkOf(bug('a-1'))] });
    await openPicker([bug('a-1'), bug('b-1', { is_open: null })]);
    expect(data.listBugs).toHaveBeenCalledWith(
      'p1',
      { limit: BUG_PAGE_SIZE },
      expect.any(AbortSignal),
    );
    expect(await view.chooseButton('A-1')).toBeNull();
    expect(await view.candidateText('B-1')).toContain('Status unknown');
    await view.choose('B-1');
    expect(data.createLink).toHaveBeenCalledWith(
      'p1',
      { tracker_item_id: 'b-1', manual_test_case_id: 'c1' },
      expect.any(String),
    );
    expect(await view.picker()).toBeNull();
    expect(await view.noticeText()).toBe('Bug linked.');
    expect(data.listLinks).toHaveBeenCalledTimes(2);
  });

  it('explains why a linked closed bug does not appear', async () => {
    await render();
    await openPicker([bug('z-9', { is_open: false })]);
    expect(await view.candidateText('Z-9')).toContain('Closed');
    await view.choose('Z-9');
    expect(await view.noticeText()).toContain('It is closed');
  });

  it.each([
    ['conflict', 'already_linked', 'already linked'],
    ['validation', 'not_a_bug', 'not a bug'],
    ['validation', 'bug_not_found', 'no longer in this project'],
    ['validation', 'case_not_found', 'cannot take links'],
  ] as const)('shows the %s refusal %s and keeps the picker', async (kind, reason, message) => {
    await render();
    await openPicker([bug('b-1')]);
    data.createLink.mockRejectedValueOnce(refusal(kind, reason));
    await view.choose('B-1');
    expect(await view.refusalText()).toContain(message);
    expect(await view.picker()).not.toBeNull();
    expect(await view.noticeText()).toBe('');
  });

  it('repeats a lost request with the same key and a refused one with a new key', async () => {
    await render();
    await openPicker([bug('b-1')]);
    data.createLink.mockRejectedValueOnce(refusal('network', undefined, true));
    await view.choose('B-1');
    data.createLink.mockRejectedValueOnce(refusal('validation', 'case_not_found'));
    await view.choose('B-1');
    await view.choose('B-1');
    const keys = data.createLink.mock.calls.map((call): unknown => call[2]);
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[1]);
  });

  it('pages with the cursor and searches from the first page', async () => {
    await render();
    await openPicker([bug('b-1')], 'next');
    data.listBugs.mockResolvedValueOnce({ items: [bug('b-2')], next_cursor: null });
    await view.loadMore();
    expect(data.listBugs).toHaveBeenLastCalledWith(
      'p1',
      { limit: BUG_PAGE_SIZE, cursor: 'next' },
      expect.any(AbortSignal),
    );
    expect(await view.candidates()).toHaveLength(2);
    expect(await view.loadMoreButton()).toBeNull();

    data.listBugs.mockResolvedValue({ items: [], next_cursor: null });
    await view.searchFor(' pay ');
    await vi.waitFor(() =>
      expect(data.listBugs).toHaveBeenLastCalledWith(
        'p1',
        { limit: BUG_PAGE_SIZE, q: 'pay' },
        expect.any(AbortSignal),
      ),
    );
    expect(await view.pickerEmptyText()).toContain('matches this search');
  });

  it('asks for a narrower search instead of listing past 200 rows', async () => {
    await render();
    await openPicker(
      Array.from({ length: 200 }, (_, index) => bug(`b-${index}`)),
      'next',
    );
    expect(await view.loadMoreButton()).toBeNull();
    expect(await view.limitNote()).not.toBeNull();
  });

  it('closes the picker on Escape without letting a surrounding dialog see it', async () => {
    await render();
    await openPicker([bug('b-1')]);
    const outer = vi.fn();
    document.body.addEventListener('keydown', outer);
    await view.escapeSearch();
    expect(await view.picker()).toBeNull();
    expect(outer).not.toHaveBeenCalled();
    document.body.removeEventListener('keydown', outer);
  });

  it('unlinks only after confirmation', async () => {
    await render({ linked: [linkOf(bug('a-1'))] });
    await view.unlink('l-a-1');
    expect(await view.dialog()).not.toBeNull();
    await view.keepLink();
    expect(data.deleteLink).not.toHaveBeenCalled();
    await view.unlink('l-a-1');
    await view.confirmUnlink();
    expect(data.deleteLink).toHaveBeenCalledWith('p1', 'l-a-1', expect.any(String));
    expect(await view.noticeText()).toBe('Bug unlinked.');
  });

  it('treats an already removed link as removed, and keeps the dialog on another refusal', async () => {
    await render({ linked: [linkOf(bug('a-1'))] });
    await view.unlink('l-a-1');
    data.deleteLink.mockRejectedValueOnce(refusal('forbidden'));
    await view.confirmUnlink();
    expect(await view.dialogText()).toContain('do not have permission');
    data.deleteLink.mockRejectedValueOnce(refusal('not_found'));
    await view.confirmUnlink();
    expect(await view.noticeText()).toContain('already been removed');
    expect(data.listLinks).toHaveBeenCalledTimes(2);
  });
});
