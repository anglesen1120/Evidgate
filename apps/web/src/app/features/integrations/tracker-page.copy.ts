import type { TrackerProviderId } from '../../core/data/tracker-data.service';
import { trackerWorkCopy } from './tracker-work.copy';

export const TRACKER_PROVIDERS: readonly TrackerProviderId[] = ['jira_cloud', 'linear'];

export const TRACKER_PAGE_COPY = {
  title: $localize`:@@tracker.page.title:Integrations`,
  description: $localize`:@@tracker.page.description:Optional. Connect Jira Cloud or Linear to import work as requirements. Evidgate works fully without them.`,
  loading: $localize`:@@tracker.page.loading:Loading integrations`,
  readOnly: $localize`:@@tracker.page.read-only:You can see tracker status. Connecting and importing need permission to change this project.`,
  statusNone: $localize`:@@tracker.card.status.none:Not connected`,
  statusActive: $localize`:@@tracker.card.status.active:Connected`,
  statusReauth: $localize`:@@tracker.card.status.reauth:Reconnect needed`,
  statusDisconnected: $localize`:@@tracker.card.status.disconnected:Disconnected`,
  disconnected: $localize`:@@tracker.card.disconnected:Disconnected. Imported requirements stay in this project.`,
  disconnect: $localize`:@@tracker.card.disconnect:Disconnect`,
  notConnected: (provider: string) =>
    $localize`:@@tracker.card.not-connected:Optional. Import epics, stories and acceptance criteria from ${provider}:provider:. Read access only.`,
  connectedSince: (date: string, provider: string) =>
    $localize`:@@tracker.card.connected-since:Connected on ${date}:date:. Read only: Evidgate never writes to ${provider}:provider:.`,
  needsReauth: (provider: string) =>
    $localize`:@@tracker.card.needs-reauth:${provider}:provider: no longer accepts this connection. Reconnect to import and sync again. Imported requirements stay.`,
  connect: (provider: string) => $localize`:@@tracker.card.connect:Connect ${provider}:provider:`,
  reconnect: (provider: string) =>
    $localize`:@@tracker.card.reconnect:Reconnect ${provider}:provider:`,
  connectAgain: (provider: string) =>
    $localize`:@@tracker.card.connect-again:Connect ${provider}:provider: again`,
  opening: (provider: string) => $localize`:@@tracker.card.opening:Opening ${provider}:provider:…`,
  notSetUp: (provider: string) =>
    $localize`:@@tracker.connect.not-set-up:${provider}:provider: is not set up on this Evidgate installation. Ask your administrator.`,
  alreadyConnected: (provider: string) =>
    $localize`:@@tracker.connect.already-connected:${provider}:provider: is already connected.`,
  openFailed: (provider: string) =>
    $localize`:@@tracker.connect.failed:Could not open ${provider}:provider:. Try again.`,
  /** The sentence the import panel shows for the same refusal: one id, one text. */
  forbidden: (provider: TrackerProviderId) => trackerWorkCopy(provider).error.forbidden,
} as const;

export const TRACKER_DISCONNECT_COPY = {
  cancel: $localize`:@@tracker.disconnect.cancel:Cancel`,
  confirm: $localize`:@@tracker.disconnect.confirm:Disconnect`,
  busy: $localize`:@@tracker.disconnect.busy:Disconnecting…`,
  title: (provider: string) =>
    $localize`:@@tracker.disconnect.title:Disconnect ${provider}:provider:?`,
  body: (provider: string) =>
    $localize`:@@tracker.disconnect.body:Evidgate deletes its stored access and stops sync. Imported requirements stay. To revoke the app itself, remove it in your ${provider}:provider: account settings.`,
  failed: (provider: string) =>
    $localize`:@@tracker.disconnect.failed:Could not disconnect ${provider}:provider:. Try again.`,
  done: (provider: string) =>
    $localize`:@@tracker.disconnect.done:${provider}:provider: disconnected`,
} as const;

export const TRACKER_CONSENT_COPY = {
  connected: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.connected.title:${provider}:provider: is connected.`,
    description: (provider: string) =>
      $localize`:@@tracker.consent.connected.description:Open Import on the ${provider}:provider: card to choose what to bring in.`,
  },
  unconfirmed: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.unconfirmed.title:We could not confirm the ${provider}:provider: connection.`,
    description: () =>
      $localize`:@@tracker.consent.unconfirmed.description:Check the card below and try again.`,
  },
  cancelled: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.cancelled.title:${provider}:provider: connection cancelled.`,
    description: () => $localize`:@@tracker.consent.cancelled.description:Nothing was changed.`,
  },
  failed: {
    title: (provider: string) =>
      $localize`:@@tracker.consent.failed.title:The ${provider}:provider: connection was not completed.`,
    description: () =>
      $localize`:@@tracker.consent.failed.description:Nothing was stored. Try connecting again.`,
  },
} as const;

export const TRACKER_INCOMPLETE_COPY = {
  heading: $localize`:@@tracker.incomplete.heading:The connection was not completed`,
  text: $localize`:@@tracker.incomplete.text:Nothing was connected. The request may have expired or been used already. Sign in if asked, open your project's Integrations page and try again.`,
  link: $localize`:@@tracker.incomplete.link:Go to Evidgate`,
} as const;
