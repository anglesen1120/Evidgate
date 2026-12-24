// What the filing dialog says in each phase: the message, the one action it offers and what is
// announced. Pure, so the six server states and every refusal are worded in one place.
import type { FilingRefusal } from '../../core/data/tracker-filing-refusal';
import type { FilingAnswer, FilingConnection } from './filing-model';
import type { FilingPhase } from './filing.store';
import { escapeInvisibleChars } from '../ui/values/ref-name-display';
import type { InlineFeedbackTone } from '../ui/states/inline-feedback.component';
import * as copy from './filing.copy';

const TEXT = copy.FILING_COPY;

export type FilingCommand =
  'confirm' | 'checkAgain' | 'finishLink' | 'tryPreview' | 'loadPreview' | 'closeRefresh';

/** The commands that send a create call, which a narrow screen may not make. */
export const SENDING_COMMANDS: Readonly<Partial<Record<FilingCommand, true>>> = {
  confirm: true,
  checkAgain: true,
  finishLink: true,
};

export interface FilingNotice {
  readonly tone: InlineFeedbackTone;
  readonly title: string;
  readonly detail: string | null;
  /** The way out is on the Integrations page. */
  readonly integrations: boolean;
  /** The issue the tracker holds; `key` is null when the server has none to show. */
  readonly issue: { readonly key: string | null; readonly url: string | null } | null;
}

export interface FilingView {
  readonly notice: FilingNotice | null;
  /** Set while a 429 wait is on screen. */
  readonly retryAfter: { readonly seconds: number | null } | null;
  readonly action: FilingCommand | null;
  readonly announcement: string;
}

const SILENT: FilingView = { notice: null, retryAfter: null, action: null, announcement: '' };

type Provider = FilingConnection['provider'];

function notice(
  tone: InlineFeedbackTone,
  title: string,
  detail: string | null = null,
  extra: Partial<Pick<FilingNotice, 'integrations' | 'issue'>> = {},
): FilingNotice {
  return { tone, title, detail, integrations: false, issue: null, ...extra };
}

interface Worded {
  readonly tone: InlineFeedbackTone;
  readonly title: string;
  readonly integrations?: boolean;
}

function refusalWords(refusal: FilingRefusal, provider: Provider, reading = false): Worded {
  const name = copy.FILING_PROVIDER_NAMES[provider];
  switch (refusal.kind) {
    case 'not_failed':
      return { tone: 'destructive', title: TEXT.notFailed };
    case 'superseded':
      return { tone: 'warning', title: TEXT.superseded };
    case 'content_refused':
      return { tone: 'destructive', title: TEXT.contentRefused };
    case 'write_disabled':
      return { tone: 'warning', title: copy.writeDisabled(name), integrations: true };
    case 'reauth_required':
      return { tone: 'warning', title: copy.reauthRequired(name), integrations: true };
    case 'target_missing':
      return {
        tone: 'warning',
        title: provider === 'jira_cloud' ? TEXT.jiraTarget : TEXT.linearTarget,
        integrations: true,
      };
    case 'provider_unavailable':
      return { tone: 'warning', title: copy.providerUnavailable(name) };
    case 'preview_changed':
      return { tone: 'warning', title: TEXT.textChanged };
    case 'not_found':
      return { tone: 'destructive', title: TEXT.notFound };
    case 'too_large':
      return { tone: 'destructive', title: TEXT.tooLarge };
    case 'forbidden':
      return { tone: 'destructive', title: TEXT.forbidden };
    case 'unauthorized':
      return { tone: 'destructive', title: TEXT.unauthorized };
    case 'lost':
      return { tone: 'warning', title: reading ? TEXT.readLost : TEXT.previewLost };
    case 'other':
      return {
        tone: 'destructive',
        title: refusal.requestId ? copy.failedWithId(refusal.requestId) : TEXT.somethingWrong,
      };
    case 'throttled':
      // The retry panel words a 429 itself.
      return { tone: 'warning', title: '' };
  }
}

function refusalAction(
  refusal: FilingRefusal,
  onPreview: boolean,
  unanswered: boolean,
): FilingCommand | null {
  if (refusal.kind === 'not_failed' || refusal.kind === 'superseded') return 'closeRefresh';
  if (refusal.kind === 'preview_changed') return 'loadPreview';
  if (onPreview) return refusal.kind === 'lost' || refusal.kind === 'other' ? 'tryPreview' : null;
  return refusal.kind === 'other' && unanswered ? 'checkAgain' : null;
}

/** "Nothing was filed" is said only when no attempt of the press can have reached the tracker. */
function refused(
  refusal: FilingRefusal,
  provider: Provider,
  onPreview: boolean,
  unanswered: boolean,
): FilingView {
  const words = refusalWords(refusal, provider);
  const detail = unanswered ? null : TEXT.nothingFiled;
  return {
    notice: notice(words.tone, words.title, detail, { integrations: words.integrations ?? false }),
    retryAfter: null,
    action: refusalAction(refusal, onPreview, unanswered),
    announcement: detail ? `${words.title} ${detail}` : words.title,
  };
}

function refusedByServer(reason: string | null, provider: Provider): FilingView {
  const name = copy.FILING_PROVIDER_NAMES[provider];
  let detail: string = TEXT.requestRefused;
  let action: FilingCommand | null = null;
  let integrations = false;
  switch (reason) {
    case 'provider_refused':
      detail =
        provider === 'jira_cloud'
          ? `${copy.providerRefused(name)} ${TEXT.jiraFields}`
          : copy.providerRefused(name);
      action = 'loadPreview';
      break;
    case 'write_disabled':
      detail = TEXT.writeNotAllowed;
      integrations = true;
      break;
    case 'token_unavailable':
      detail = copy.tokenUnavailable(name);
      integrations = true;
      break;
    case 'preview_changed':
      detail = TEXT.textChanged;
      action = 'loadPreview';
      break;
    case 'source_not_failed':
      detail = TEXT.notFailed;
      action = 'closeRefresh';
      break;
  }
  return {
    notice: notice('destructive', TEXT.notFiled, detail, { integrations }),
    retryAfter: null,
    action,
    announcement: TEXT.notFiled,
  };
}

/** A status read refused after the filing was reserved: its own words, never "nothing was filed". */
function readFailed(
  refusal: Exclude<FilingRefusal, { kind: 'throttled' }>,
  provider: Provider,
): FilingView {
  const name = copy.FILING_PROVIDER_NAMES[provider];
  const words = refusalWords(refusal, provider, true);
  const detail = refusal.kind === 'lost' ? copy.answerLostText(name) : null;
  return {
    notice: notice(words.tone, words.title, detail, { integrations: words.integrations ?? false }),
    retryAfter: null,
    action: refusal.kind === 'lost' || refusal.kind === 'other' ? 'checkAgain' : null,
    announcement: words.title,
  };
}

function answered(
  filing: FilingAnswer,
  polling: boolean,
  provider: Provider,
  unanswered: boolean,
  refusal: FilingRefusal | null = null,
): FilingView {
  if (refusal !== null) {
    if (refusal.kind !== 'throttled') return readFailed(refusal, provider);
    // The request is still with the server: keep saying so beside the wait.
    const kept = answered(filing, false, provider, unanswered);
    return { ...kept, action: null, retryAfter: { seconds: refusal.retryAfterSeconds } };
  }
  const name = copy.FILING_PROVIDER_NAMES[provider];
  const key = filing.issueKey === null ? null : escapeInvisibleChars(filing.issueKey, false);
  const exists = (tone: InlineFeedbackTone, detail: string, action: FilingCommand | null) => {
    const title = copy.filedHeadline(filing.outcome, key ?? TEXT.noKey);
    const extra = { issue: { key, url: filing.url } };
    return {
      notice: notice(tone, title, detail, extra),
      retryAfter: null,
      action,
      announcement: title,
    };
  };
  const waiting = (title: string, detail: string | null, action: FilingCommand | null) => ({
    notice: notice(polling ? 'info' : 'warning', title, detail),
    retryAfter: null,
    action,
    announcement: title,
  });
  switch (filing.state) {
    case 'linked':
      return exists('success', copy.linkedText(name), null);
    case 'created':
      return exists('success', TEXT.createdText, null);
    case 'link_failed':
      return exists('warning', TEXT.linkFailedText, 'finishLink');
    case 'reserved':
      return polling
        ? waiting(copy.stillSending(name), TEXT.autoCheck, null)
        : waiting(copy.noResultYet(name), null, 'checkAgain');
    case 'unknown': {
      const view = waiting(copy.answerFromLost(name), copy.unknownText(name), 'checkAgain');
      return unanswered ? { ...view, announcement: copy.stillNoAnswer(name) } : view;
    }
    case 'refused':
      return refusedByServer(filing.refusalReason, provider);
  }
}

export function filingView(
  phase: FilingPhase,
  provider: Provider,
  unanswered: boolean,
): FilingView {
  const name = copy.FILING_PROVIDER_NAMES[provider];
  switch (phase.kind) {
    case 'idle':
    case 'choose':
      return SILENT;
    case 'previewing':
      return { ...SILENT, announcement: TEXT.building };
    case 'confirm':
      return {
        ...SILENT,
        action: 'confirm',
        announcement: phase.changed ? TEXT.changed : TEXT.ready,
      };
    case 'sending':
      return { ...SILENT, announcement: copy.sendingTo(name) };
    case 'preview_failed':
      return phase.refusal.kind === 'throttled'
        ? { ...SILENT, retryAfter: { seconds: phase.refusal.retryAfterSeconds } }
        : refused(phase.refusal, provider, true, unanswered);
    case 'send_failed': {
      if (phase.refusal.kind !== 'throttled')
        return refused(phase.refusal, provider, false, unanswered);
      const kept = phase.filing ? answered(phase.filing, false, provider, unanswered) : SILENT;
      const retryAfter = { seconds: phase.refusal.retryAfterSeconds };
      return { notice: kept.notice, retryAfter, action: null, announcement: '' };
    }
    case 'answer_lost':
      return {
        notice: notice('warning', TEXT.answerLostTitle, copy.answerLostText(name)),
        retryAfter: null,
        action: 'checkAgain',
        announcement: TEXT.answerLostTitle,
      };
    case 'result':
      return answered(phase.filing, phase.polling, provider, unanswered, phase.refusal);
  }
}
