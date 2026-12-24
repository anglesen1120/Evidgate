// One test send and the reads of its result. Component scoped: leaving the screen ends the reads. A
// send is never repeated by itself, and the recipient is never part of any answer.

import { computed, DestroyRef, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import { type ApiError, isApiRequestError } from '@web/core/http/api-error';
import { createRetryAfterWait } from '@web/core/http/retry';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { OperatorApi } from '../api/operator-api';
import { type MailTest, readMailTestWire } from './mail-wire';

export const MAIL_TEST_POLL_MS = 3000;
/** Reads made by themselves before the operator has to ask. */
export const MAIL_TEST_POLLS = 10;

export interface TestProblem {
  readonly heading: string;
  readonly message: string;
  readonly requestId: string | null;
  readonly signInAgain: boolean;
  /** An answer to the operator's own click takes focus; a failed background read does not. */
  readonly takesFocus: boolean;
}

interface State {
  readonly test: MailTest | null;
  readonly busy: boolean;
  readonly checking: boolean;
  /** No further read is scheduled. */
  readonly stopped: boolean;
  readonly reauth: boolean;
  readonly problem: TestProblem | null;
}

const INITIAL: State = {
  test: null,
  busy: false,
  checking: false,
  stopped: false,
  reauth: false,
  problem: null,
};

export const MailTestStore = signalStore(
  withState(INITIAL),
  withProps(() => ({
    _api: inject(OperatorApi),
    _wait: createRetryAfterWait(),
    _poll: { timer: undefined as ReturnType<typeof setTimeout> | undefined, run: 0 },
  })),
  withComputed((store) => ({
    /** The server asked for a pause before the next send. */
    waiting: computed(() => !store._wait.ready()),
  })),
  withMethods((store) => {
    const stopPolling = (): void => {
      clearTimeout(store._poll.timer);
      store._poll.timer = undefined;
    };

    const read = async (): Promise<void> => {
      const test = store.test();
      if (test === null || store.checking()) return;
      patchState(store, { checking: true });
      try {
        const path = `/mail/diagnostics/${encodeURIComponent(test.id)}`;
        const { value } = await store._api.call('GET', path, readMailTestWire);
        if (store.test()?.id !== test.id) return;
        patchState(store, { test: value, problem: null });
        if (value.state !== 'queued') stopPolling();
      } catch (failure) {
        if (!isApiRequestError(failure)) throw failure;
        if (store.test()?.id !== test.id) return;
        stopPolling();
        if (failure.error.kind !== 'unauthenticated') {
          patchState(store, { problem: unread(failure.error), stopped: true });
        }
      } finally {
        patchState(store, { checking: false });
      }
    };

    const poll = (left: number): void => {
      const { run } = store._poll;
      store._poll.timer = setTimeout(async () => {
        await read();
        const over = store.test()?.state !== 'queued' || store.stopped();
        // A newer send, or leaving the screen, has taken over.
        if (run !== store._poll.run || over) return;
        if (left > 1) poll(left - 1);
        else patchState(store, { stopped: true });
      }, MAIL_TEST_POLL_MS);
    };

    const end = (): void => {
      store._poll.run += 1;
      stopPolling();
    };

    inject(DestroyRef).onDestroy(() => {
      end();
      store._wait.clear();
    });

    return {
      /** `etag` names the settings the message is sent under; `stale` reads them again. */
      async send(etag: string, stale: () => Promise<void>): Promise<void> {
        if (store.busy() || !store._wait.ready()) return;
        end();
        const { run } = store._poll;
        patchState(store, { ...INITIAL, busy: true, checking: store.checking() });
        try {
          const { value } = await store._api.call('POST', '/mail/diagnostics', readMailTestWire, {
            etag,
          });
          if (run !== store._poll.run) return;
          patchState(store, { test: value });
          poll(MAIL_TEST_POLLS);
        } catch (failure) {
          if (!isApiRequestError(failure)) throw failure;
          const { error } = failure;
          if (error.kind === 'precondition_failed') await stale();
          if (error.kind === 'rate_limited') store._wait.start(error.retryAfterSeconds);
          if (error.code === 'sign_in_required') patchState(store, { reauth: true });
          else if (error.kind !== 'unauthenticated') {
            patchState(store, { problem: notSent(error) });
          }
        } finally {
          patchState(store, { busy: false });
        }
      },
      check: read,
      closeReauth(): void {
        patchState(store, { reauth: false });
      },
    };
  }),
);

export type MailTestStore = InstanceType<typeof MailTestStore>;

function problem(error: ApiError, heading: string, message: string): TestProblem {
  const requestId = error.requestId === null ? null : escapeFormatChars(error.requestId);
  return { heading, message, requestId, signInAgain: false, takesFocus: true };
}

function unread(error: ApiError): TestProblem {
  const heading = $localize`:@@console.mail-test.unread-title:The result could not be read`;
  const message = $localize`:@@console.mail-test.unread:The test was queued, but its result could not be read. Check again.`;
  return { ...problem(error, heading, message), takesFocus: false };
}

function notSent(error: ApiError): TestProblem {
  const heading = $localize`:@@console.mail-test.not-sent-title:The test was not sent`;
  const message = refusalText(error);
  if (message !== null) {
    const shown = problem(error, heading, message);
    return error.kind === 'csrf_failed' ? { ...shown, signInAgain: true } : shown;
  }
  return problem(
    error,
    $localize`:@@console.mail-test.unconfirmed-title:The test may not have been sent`,
    $localize`:@@console.mail-test.unconfirmed:The server did not confirm the request, so a test may or may not be queued. Look in the operations mailbox before sending another: each request counts toward the hourly limit.`,
  );
}

/** What a refused send means; `null` when the server did not say whether it queued one. */
function refusalText(error: ApiError): string | null {
  if (error.code === 'diagnostic_recipient_missing') {
    return $localize`:@@console.mail-test.no-recipient:This deployment has no test recipient configured, so nothing was sent. It is set in the deployment configuration, not here.`;
  }
  if (error.code === 'mail_disabled') {
    return $localize`:@@console.mail-test.mail-off:Outgoing mail is turned off in this deployment, so nothing was sent. Publishing settings does not turn it on.`;
  }
  switch (error.kind) {
    case 'precondition_failed':
      return $localize`:@@console.mail-test.stale:The mail settings changed after this screen read them, so nothing was sent. The screen has read them again: check them, then send the test again.`;
    case 'rate_limited':
      return waitText(error.retryAfterSeconds);
    case 'forbidden':
      return $localize`:@@console.mail-test.forbidden:This account may not send a test message. Nothing was sent.`;
    case 'csrf_failed':
      return $localize`:@@console.mail-test.csrf:The request could not be verified and nothing was sent. Sign in again.`;
  }
  if (error.status === 503) {
    return $localize`:@@console.mail-test.unavailable:The operator service is not available right now. Nothing was sent. Try again shortly.`;
  }
  return error.status >= 400 && error.status < 500
    ? $localize`:@@console.mail-test.refused:The server did not accept the request. Nothing was sent.`
    : null;
}

function waitText(seconds: number | null): string {
  // No usable pause reads like none at all: Send stays enabled, so no wait may be named.
  if (seconds === null || !Number.isFinite(seconds) || seconds <= 0) {
    return $localize`:@@console.mail-test.limited:Test sends are limited to three per hour for the whole platform. Nothing was sent. Try again later.`;
  }
  const minutes = Math.max(1, Math.ceil(seconds / 60));
  return $localize`:@@console.mail-test.limited-wait:Test sends are limited to three per hour for the whole platform. Nothing was sent. Wait about ${minutes}:minutes: min, then try again.`;
}
