// Copy of the sync status and import parts of a connected tracker card.
import type {
  TrackerImportResponse,
  TrackerProviderId,
} from '../../core/data/tracker-data.service';
import type { TrackerSyncReason } from '../../core/data/tracker-reasons';

type StopReason = NonNullable<TrackerImportResponse['stop_reason']>;

/** Product names: never translated. */
export const TRACKER_PROVIDER_NAMES: Readonly<Record<TrackerProviderId, string>> = {
  jira_cloud: 'Jira Cloud',
  linear: 'Linear',
};

function syncCopy(provider: string) {
  return {
    title: $localize`:@@tracker.work.sync.title:Sync status`,
    loading: $localize`:@@tracker.work.sync.loading:Loading sync status`,
    loadFailed: $localize`:@@tracker.work.sync.load-failed:Could not load sync status.`,
    retry: $localize`:@@tracker.work.retry:Retry`,
    syncNow: $localize`:@@tracker.work.sync.now:Sync now`,
    inProgress: $localize`:@@tracker.work.sync.in-progress:Sync in progress`,
    lastFullSync: $localize`:@@tracker.work.sync.last-full:Last full sync`,
    nextSync: $localize`:@@tracker.work.sync.next-sync:Next sync`,
    nextTry: $localize`:@@tracker.work.sync.next-try:Next try`,
    counts: $localize`:@@tracker.work.sync.counts:Last finished run`,
    selectionRequired: $localize`:@@tracker.work.sync.selection-required:Import once first.`,
    requestFailed: $localize`:@@tracker.work.sync.request-failed:Could not start sync. Try again.`,
    stillWaiting: $localize`:@@tracker.work.sync.still-waiting:Still waiting for ${provider}:provider:; nothing new was queued.`,
    partialSuffix: $localize`:@@tracker.work.sync.partial-suffix:What was not read was left unchanged.`,
    states: {
      queued: {
        label: $localize`:@@tracker.work.sync.queued:Queued`,
        sentence: $localize`:@@tracker.work.sync.queued-sentence:Sync is waiting to start.`,
      },
      running: {
        label: $localize`:@@tracker.work.sync.running:Syncing`,
        sentence: $localize`:@@tracker.work.sync.running-sentence:Reading from ${provider}:provider:.`,
      },
      never: {
        label: $localize`:@@tracker.work.sync.never:Not synced yet`,
        sentence: $localize`:@@tracker.work.sync.never-sentence:Import once to choose what sync keeps up to date.`,
        reconnectSentence: $localize`:@@tracker.work.sync.never-reconnect-sentence:Reconnect ${provider}:provider: first. Then import once to choose what sync keeps up to date.`,
      },
      waiting: {
        label: $localize`:@@tracker.work.sync.waiting:Waiting`,
        sentence: $localize`:@@tracker.work.sync.waiting-sentence:${provider}:provider: asked us to wait.`,
      },
      upToDate: {
        label: $localize`:@@tracker.work.sync.up-to-date:Up to date`,
        sentence: $localize`:@@tracker.work.sync.up-to-date-sentence:The last sync finished.`,
      },
      skips: {
        label: $localize`:@@tracker.work.sync.skips:Completed with skips`,
        sentence: $localize`:@@tracker.work.sync.skips-sentence:Some issues were skipped.`,
      },
      partial: { label: $localize`:@@tracker.work.sync.partial:Partly synced` },
      failed: { label: $localize`:@@tracker.work.sync.failed:Sync failed` },
    },
  };
}

function syncReasons(
  provider: TrackerProviderId,
): Readonly<Record<Exclude<TrackerSyncReason, 'skipped_items'>, string>> {
  const name = TRACKER_PROVIDER_NAMES[provider];
  const reconnect = $localize`:@@tracker.work.reason.reconnect:${name}:provider: needs to be reconnected.`;
  return {
    throttled: $localize`:@@tracker.work.reason.throttled:${name}:provider: asked us to slow down.`,
    deadline: $localize`:@@tracker.work.reason.deadline:The run ran out of time.`,
    item_cap: $localize`:@@tracker.work.reason.item-cap:The run reached its item limit.`,
    unavailable: $localize`:@@tracker.work.reason.unavailable:${name}:provider: could not be reached.`,
    unauthorized: reconnect,
    needs_reauth: reconnect,
    forbidden: $localize`:@@tracker.work.reason.forbidden:${name}:provider: did not allow reading these items.`,
    disconnected: $localize`:@@tracker.work.reason.disconnected:The connection was removed during the run.`,
    selection_changed: $localize`:@@tracker.work.reason.selection-changed:The import choice changed during the run.`,
    superseded: $localize`:@@tracker.work.reason.superseded:A newer run replaced this one.`,
    conflict: $localize`:@@tracker.work.reason.conflict:Changes happened at the same time.`,
    resource_not_offered:
      provider === 'jira_cloud'
        ? $localize`:@@tracker.work.reason.site-not-offered:The chosen site is no longer available.`
        : $localize`:@@tracker.work.reason.team-not-offered:The chosen team is no longer available.`,
    invalid_filter: $localize`:@@tracker.work.reason.invalid-filter:${name}:provider: no longer accepts the saved filter. Import again with a new one.`,
    invalid_cursor: $localize`:@@tracker.work.reason.invalid-cursor:The run could not resume where it stopped.`,
    invalid_response: $localize`:@@tracker.work.reason.invalid-response:${name}:provider: sent an answer we could not read.`,
    parent_overflow: $localize`:@@tracker.work.reason.parent-overflow:Too many items are waiting for their parent. Narrow the filter.`,
    failed: $localize`:@@tracker.work.reason.failed:The sync could not finish.`,
  };
}

function formCopy(provider: TrackerProviderId) {
  const jira = provider === 'jira_cloud';
  return {
    loadingResources: jira
      ? $localize`:@@tracker.work.import.loading-sites:Loading sites`
      : $localize`:@@tracker.work.import.loading-teams:Loading teams`,
    noResources: jira
      ? $localize`:@@tracker.work.import.no-sites:No site is available to this connection.`
      : $localize`:@@tracker.work.import.no-teams:No team is available to this connection.`,
    resource: jira
      ? $localize`:@@tracker.work.import.site:Site`
      : $localize`:@@tracker.work.import.team:Team`,
    chooseResource: jira
      ? $localize`:@@tracker.work.import.choose-site:Choose a site.`
      : $localize`:@@tracker.work.import.choose-team:Choose a team.`,
    selectPlaceholder: jira
      ? $localize`:@@tracker.work.import.select-site:Select a site`
      : $localize`:@@tracker.work.import.select-team:Select a team`,
    notOffered: jira
      ? $localize`:@@tracker.work.import.site-not-offered:That site cannot be used here. A Jira connection stays on the first site it imported.`
      : $localize`:@@tracker.work.import.team-not-offered:That team cannot be used here.`,
    optional: $localize`:@@tracker.work.import.optional:(optional)`,
    projectRef: jira
      ? $localize`:@@tracker.work.import.project-key:Project key`
      : $localize`:@@tracker.work.import.project-id:Project id`,
    epicRef: $localize`:@@tracker.work.import.epic-key:Epic key`,
    query: $localize`:@@tracker.work.import.jql:JQL`,
    acceptanceField: $localize`:@@tracker.work.import.acceptance-field:Acceptance criteria field id`,
    acceptanceHint: $localize`:@@tracker.work.import.acceptance-hint:Empty: read the Acceptance criteria section of the description.`,
    cycleRef: $localize`:@@tracker.work.import.cycle-id:Cycle id`,
    bugLabel: $localize`:@@tracker.work.import.bug-label:Bug label`,
    bugLabelHint: $localize`:@@tracker.work.import.bug-label-hint:Empty means “bug”.`,
  };
}

function previewCopy() {
  return {
    previewButton: $localize`:@@tracker.work.preview.action:Preview`,
    previewing: $localize`:@@tracker.work.preview.busy:Loading preview…`,
    previewTitle: $localize`:@@tracker.work.preview.title:Preview: nothing has been imported yet`,
    caption: $localize`:@@tracker.work.preview.caption:Issues that would be imported`,
    key: $localize`:@@tracker.work.preview.key:Key`,
    kind: $localize`:@@tracker.work.preview.kind:Kind`,
    titleColumn: $localize`:@@tracker.work.preview.title-column:Title`,
    criteria: $localize`:@@tracker.work.preview.criteria:AC`,
    becomes: $localize`:@@tracker.work.preview.becomes:Becomes`,
    kinds: {
      story: $localize`:@@tracker.work.preview.kind-story:Story`,
      epic: $localize`:@@tracker.work.preview.kind-epic:Epic`,
      bug: $localize`:@@tracker.work.preview.kind-bug:Bug`,
      other: $localize`:@@tracker.work.preview.kind-other:Other`,
    },
    requirement: $localize`:@@tracker.work.preview.requirement:Requirement`,
    trackerItem: $localize`:@@tracker.work.preview.tracker-item:Tracker item only`,
    showMore: $localize`:@@tracker.work.preview.show-more:Show more`,
    loadingMore: $localize`:@@tracker.work.preview.loading-more:Loading more…`,
    moreNote: $localize`:@@tracker.work.preview.more-note:Import reads all matches, not only those shown.`,
    empty: $localize`:@@tracker.work.preview.empty:No issues match. Nothing to import.`,
    importButton: $localize`:@@tracker.work.preview.import:Import matching issues`,
    importing: $localize`:@@tracker.work.preview.importing:Importing… keep this page open.`,
  };
}

function resultCopy(provider: string) {
  return {
    title: $localize`:@@tracker.work.result.title:Import result`,
    finished: $localize`:@@tracker.work.result.finished:Import finished`,
    finishedSkips: $localize`:@@tracker.work.result.finished-skips:Import finished, but some issues were skipped`,
    stopped: $localize`:@@tracker.work.result.stopped:Import stopped early. Not everything was imported.`,
    continueImport: $localize`:@@tracker.work.result.continue:Continue import`,
    startAgain: $localize`:@@tracker.work.result.start-again:Start again`,
    read: $localize`:@@tracker.work.result.read:Read`,
    created: $localize`:@@tracker.work.result.created:Created (criteria included)`,
    updated: $localize`:@@tracker.work.result.updated:Updated`,
    unchanged: $localize`:@@tracker.work.result.unchanged:Unchanged`,
    skipped: $localize`:@@tracker.work.result.skipped:Skipped`,
    trackerItems: $localize`:@@tracker.work.result.tracker-items:Tracker items only`,
    removed: $localize`:@@tracker.work.result.removed:Removed`,
    parentsUnresolved: $localize`:@@tracker.work.result.parents:Parent not found`,
    reasons: {
      item_cap: $localize`:@@tracker.work.stop.item-cap:It reached the limit for one run.`,
      throttled: $localize`:@@tracker.work.stop.throttled:${provider}:provider: asked us to slow down. Wait a little, then continue.`,
      deadline: $localize`:@@tracker.work.stop.deadline:It ran out of time.`,
      unavailable: $localize`:@@tracker.work.stop.unavailable:${provider}:provider: could not be reached.`,
      unauthorized: $localize`:@@tracker.work.stop.unauthorized:${provider}:provider: refused access. Reconnect, then import again.`,
      parent_overflow: $localize`:@@tracker.work.stop.parent-overflow:Too many items are waiting for their parent. Narrow the filter or import the epics first.`,
    } satisfies Readonly<Record<StopReason, string>>,
    stopOther: $localize`:@@tracker.work.stop.other:It stopped before the end.`,
  };
}

function errorCopy(provider: string) {
  return {
    unavailable: $localize`:@@tracker.work.error.unavailable:${provider}:provider: could not be reached. Try again.`,
    refusedFilter: $localize`:@@tracker.work.error.filter:${provider}:provider: did not accept this filter. Check the values.`,
    notSetUp: $localize`:@@tracker.work.error.not-set-up:${provider}:provider: is not set up on this Evidgate installation. Ask your administrator.`,
    forbidden: $localize`:@@tracker.work.error.forbidden:You no longer have permission to change this project.`,
    throttled: $localize`:@@tracker.work.error.throttled:Too many requests. Wait, then try again.`,
    other: $localize`:@@tracker.work.error.other:The request failed. Try again.`,
  };
}

/** The sentences of one provider's card; read it through `trackerWorkCopy`. */
export class TrackerWorkCopy {
  readonly importTitle = $localize`:@@tracker.work.import.title:Import`;
  readonly importFrom: string;
  readonly sync;
  readonly syncReasons;
  readonly form;
  readonly preview = previewCopy();
  readonly result;
  readonly error;

  constructor(provider: TrackerProviderId) {
    const name = TRACKER_PROVIDER_NAMES[provider];
    this.importFrom = $localize`:@@tracker.work.import.from:Import from ${name}:provider:`;
    this.sync = syncCopy(name);
    this.syncReasons = syncReasons(provider);
    this.form = formCopy(provider);
    this.result = resultCopy(name);
    this.error = errorCopy(name);
  }
}

const cache = new Map<TrackerProviderId, TrackerWorkCopy>();

export function trackerWorkCopy(provider: TrackerProviderId): TrackerWorkCopy {
  const known = cache.get(provider);
  if (known) return known;
  const built = new TrackerWorkCopy(provider);
  cache.set(provider, built);
  return built;
}
