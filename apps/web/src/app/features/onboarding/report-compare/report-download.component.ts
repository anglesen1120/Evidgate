// Hands the browser to one raw report behind the artifact download gate. Storage answers with an
// attachment disposition, so the bytes are saved and never rendered.

import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  InjectionToken,
  input,
  signal,
} from '@angular/core';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';

import { ReportComparisonDataService } from '../../../core/data/report-comparison-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';

const ARTIFACT_READ = 'artifact:read';
/**
 * Follows a signed URL in a new tab, so an expired link or a storage error never replaces the app.
 * The link exists only for the click. A token so a spec records the call instead of leaving.
 */
export const OPEN_DOWNLOAD = new InjectionToken<(url: string) => void>(
  'evidgate.onboarding.open-download',
  {
    providedIn: 'root',
    factory: () => {
      const document = inject(DOCUMENT);
      return (url: string): void => {
        const link = document.createElement('a');
        link.href = url;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.referrerPolicy = 'no-referrer';
        document.body.append(link);
        link.click();
        link.remove();
      };
    },
  },
);

interface DownloadState {
  readonly artifactId: string;
  readonly busy: boolean;
  readonly error: ApiError | null;
}

@Component({
  selector: 'app-report-download',
  imports: [HlmAlertImports, HlmButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 justify-items-start gap-(--eg-space-2)' },
  template: `
    <button
      type="button"
      hlmBtn
      [variant]="'outline'"
      class="h-auto min-h-(--eg-control-touch) max-w-full whitespace-normal aria-disabled:cursor-default aria-disabled:bg-muted aria-disabled:text-muted-foreground disabled:bg-muted disabled:text-muted-foreground disabled:opacity-100"
      [disabled]="!permitted()"
      [attr.aria-disabled]="!permitted() || busy() || waiting()"
      [attr.aria-busy]="busy()"
      [attr.aria-describedby]="permitted() ? null : 'onboarding-compare-download-reason'"
      (click)="download()"
      data-testid="onboarding-compare-download"
    >
      {{ busy() ? preparingLabel : downloadLabel }}
    </button>
    @if (!permitted()) {
      <p
        class="m-0 text-muted-foreground"
        id="onboarding-compare-download-reason"
        data-testid="onboarding-compare-download-reason"
      >
        {{ noPermission }}
      </p>
    }
    @if (failure(); as error) {
      <div
        hlmAlert
        role="alert"
        class="grid min-w-0 gap-(--eg-space-1) border-(--eg-danger-fg) bg-(--eg-danger-bg) text-(--eg-text)"
        data-testid="onboarding-compare-download-error"
      >
        <p class="m-0">{{ failed }}</p>
        @if (error.message) {
          <p class="m-0 wrap-anywhere" data-testid="onboarding-compare-download-server">
            <bdi>{{ error.message }}</bdi>
          </p>
        }
        @if (retryAfterNote(); as note) {
          <p class="m-0">{{ note }}</p>
        }
        @if (error.requestId) {
          <p class="m-0 text-xs">
            {{ requestIdLabel }}: <bdi class="font-mono wrap-anywhere">{{ error.requestId }}</bdi>
          </p>
        }
      </div>
    }
    <p class="m-0 text-muted-foreground" [class.sr-only]="!started()" role="status">
      @if (busy()) {
        {{ preparingLabel }}
      } @else if (started()) {
        {{ startedLabel }} {{ blockedHint }}
      }
    </p>
  `,
})
export class ReportDownloadComponent {
  private readonly data = inject(ReportComparisonDataService);
  private readonly session = inject(SessionStore);
  private readonly openDownload = inject(OPEN_DOWNLOAD);
  private readonly wait = createRetryAfterWait();
  private destroyed = false;

  readonly artifactId = input.required<string>();

  private readonly state = signal<DownloadState | null>(null);
  private readonly startedId = signal<string | null>(null);
  /** A state left by another report is not this one's. */
  private readonly current = computed(() => {
    const state = this.state();
    return state?.artifactId === this.artifactId() ? state : null;
  });
  protected readonly permitted = computed(() => this.session.has(ARTIFACT_READ));
  protected readonly busy = computed(() => this.current()?.busy ?? false);
  protected readonly failure = computed(() => this.current()?.error ?? null);
  protected readonly started = computed(() => this.startedId() === this.artifactId());
  protected readonly waiting = computed(() => !this.wait.ready());
  protected readonly retryAfterNote = computed(() => {
    const seconds = this.failure()?.retryAfterSeconds ?? null;
    if (seconds === null) return null;
    return $localize`:@@onboarding.compare.download-retry-after:Retry after: ${seconds}:seconds: s`;
  });

  protected readonly downloadLabel = $localize`:@@onboarding.compare.download:Download the raw report`;
  protected readonly preparingLabel = $localize`:@@onboarding.compare.download-preparing:Preparing the download…`;
  protected readonly startedLabel = $localize`:@@onboarding.compare.download-saved:Download started.`;
  protected readonly blockedHint = $localize`:@@onboarding.compare.download-blocked-hint:If nothing was downloaded, allow pop-ups for this site and try again.`;
  protected readonly failed = $localize`:@@onboarding.compare.download-failed:The report was not downloaded.`;
  protected readonly noPermission = $localize`:@@onboarding.compare.download-permission:Downloading needs the artifact:read permission. Ask a project administrator.`;
  protected readonly requestIdLabel = $localize`:@@onboarding.sample.request-id:Request ID`;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      this.wait.clear();
    });
  }

  protected async download(): Promise<void> {
    if (!this.permitted() || this.busy() || this.waiting()) return;
    const artifactId = this.artifactId();
    // The state object is the request's token: a later request replaces it.
    const request: DownloadState = { artifactId, busy: true, error: null };
    this.state.set(request);
    this.startedId.set(null);
    try {
      const { download_url } = await this.data.getDownloadUrl(artifactId);
      if (this.destroyed || this.state() !== request) return;
      this.state.set(null);
      // An answer for a report no longer shown must not start a download.
      if (this.artifactId() !== artifactId) return;
      this.openDownload(download_url);
      this.startedId.set(artifactId);
    } catch (cause) {
      if (this.destroyed) return;
      if (!isApiRequestError(cause)) throw cause;
      if (cause.error.kind === 'rate_limited' || cause.error.kind === 'unavailable') {
        this.wait.start(cause.error.retryAfterSeconds);
      }
      if (this.state() !== request) return;
      this.state.set(
        this.artifactId() === artifactId ? { ...request, busy: false, error: cause.error } : null,
      );
    }
  }
}
