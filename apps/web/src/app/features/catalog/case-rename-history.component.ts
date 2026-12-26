import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  input,
  resource,
} from '@angular/core';
import { CaseListDataService } from '../../core/data/case-list-data.service';
import { isApiRequestError, type ApiError } from '../../core/http/api-error';
import { createRetryAfterWait } from '../../core/http/retry';
import { AbsoluteTimeComponent } from '../../shared/time/absolute-time.component';
import { RetryAfterComponent } from '../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { escapeFormatChars } from '../../shared/ui/values/ref-name-display';
import { CATALOG_RECORD } from './case-record.copy';

/** Every detected move of one case's test file, newest first as the case read returns them. */
@Component({
  selector: 'app-case-rename-history',
  imports: [AbsoluteTimeComponent, InlineFeedbackComponent, RetryAfterComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <h3 class="eg-type-subsection-title mb-(--eg-space-2)">{{ copy.renames }}</h3>
    @if (history.isLoading()) {
      <p class="m-0 text-muted-foreground" role="status">{{ copy.renamesLoading }}</p>
    } @else if (history.error()) {
      @let failed = failure();
      @let timed = failed && timedKind(failed);
      <app-inline-feedback
        [tone]="'destructive'"
        [title]="copy.renamesFailed"
        [actionLabel]="failed?.retryable && !timed ? copy.renamesRetry : undefined"
        (action)="history.reload()"
      >
        @if (timed) {
          <app-retry-after
            [kind]="timed"
            [retryAfterSeconds]="failed?.retryAfterSeconds ?? null"
            [retryEligible]="retryWait.ready()"
            [requestId]="failed?.requestId ?? null"
            (retry)="history.reload()"
          />
        } @else if (failed?.requestId; as id) {
          <p class="m-0">
            {{ copy.requestId }}: <code class="wrap-anywhere">{{ id }}</code>
          </p>
        }
      </app-inline-feedback>
    } @else {
      @for (move of history.value(); track move.detected_at + move.commit_sha + move.from_path) {
        <dl class="hlm-field-grid mb-(--eg-space-3)" data-catalog-rename>
          <div class="hlm-field-wide">
            <dt class="text-muted-foreground">{{ copy.renameFrom }}</dt>
            <dd class="m-0 min-w-0 wrap-anywhere">
              <bdi>{{ display(move.from_path) }}</bdi>
            </dd>
          </div>
          <div class="hlm-field-wide">
            <dt class="text-muted-foreground">{{ copy.renameTo }}</dt>
            <dd class="m-0 min-w-0 wrap-anywhere">
              <bdi>{{ display(move.to_path) }}</bdi>
            </dd>
          </div>
          <div>
            <dt class="text-muted-foreground">{{ copy.renameCommit }}</dt>
            <dd class="m-0 min-w-0 wrap-anywhere">
              <code>{{ display(move.commit_sha) }}</code>
            </dd>
          </div>
          <div>
            <dt class="text-muted-foreground">{{ copy.renameAt }}</dt>
            <dd class="m-0"><app-absolute-time [value]="move.detected_at" /></dd>
          </div>
        </dl>
      } @empty {
        <p class="m-0 text-muted-foreground">{{ copy.renamesEmpty }}</p>
      }
      @if (history.value()?.length) {
        <p class="m-0 text-muted-foreground">{{ copy.renamesNote }}</p>
      }
    }
  `,
})
export class CaseRenameHistoryComponent {
  private readonly data = inject(CaseListDataService);
  readonly caseId = input.required<string>();
  protected readonly copy = CATALOG_RECORD;
  protected readonly display = escapeFormatChars;
  protected readonly retryWait = createRetryAfterWait();
  protected readonly history = resource({
    params: () => this.caseId(),
    loader: async ({ params, abortSignal }) => {
      this.retryWait.clear();
      try {
        return (await this.data.detail(params, abortSignal)).renames;
      } catch (cause) {
        if (!abortSignal.aborted && isApiRequestError(cause))
          this.retryWait.start(cause.error.retryAfterSeconds);
        throw cause;
      }
    },
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => this.retryWait.clear());
  }

  protected failure(): ApiError | null {
    const cause = this.history.error();
    return isApiRequestError(cause) ? cause.error : null;
  }

  /** The kind of a retryable refusal that names its own wait panel. */
  protected timedKind(failed: ApiError): 'rate_limited' | 'unavailable' | null {
    if (!failed.retryable) return null;
    if (failed.kind === 'rate_limited') return failed.kind;
    return failed.kind === 'unavailable' && failed.retryAfterSeconds !== null ? failed.kind : null;
  }
}
