import { ChangeDetectionStrategy, Component, inject, viewChildren } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import type { TrackerProviderId } from '../../core/data/tracker-data.service';
import { ShellIconComponent } from '../../shell/layout/shell-icon.component';
import { DesktopRequiredNoticeComponent } from '../../shared/ui/narrow/desktop-required-notice.component';
import { PageHeaderComponent } from '../../shared/ui/page-header/page-header.component';
import { ForbiddenPatternComponent } from '../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../../shared/ui/states/live-status.component';
import { RequestStateComponent } from '../../shared/ui/states/request-state.component';
import { TrackerConnectionsStore } from './tracker-connections.store';
import { TrackerConsentNoticeComponent } from './tracker-consent-notice.component';
import { TrackerDisconnectDialogComponent } from './tracker-disconnect-dialog.component';
import { TRACKER_PAGE_COPY } from './tracker-page.copy';
import { TrackerProviderCardComponent } from './tracker-provider-card.component';

@Component({
  selector: 'app-tracker-integrations-page',
  imports: [
    ShellIconComponent,
    PageHeaderComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    LiveStatusComponent,
    DesktopRequiredNoticeComponent,
    TrackerConsentNoticeComponent,
    TrackerProviderCardComponent,
    TrackerDisconnectDialogComponent,
  ],
  providers: [TrackerConnectionsStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-5)' },
  template: `
    <header class="flex min-w-0 items-start gap-(--eg-space-4)">
      <span
        aria-hidden="true"
        class="grid size-(--eg-space-9) shrink-0 place-items-center rounded-(--eg-radius-md) border border-border bg-(--eg-accent-soft) text-primary md:size-(--eg-space-10)"
      >
        <app-shell-icon [name]="'plug'" class="size-(--eg-space-6)" />
      </span>
      <app-page-header class="min-w-0" [title]="copy.title" [description]="copy.description" />
    </header>
    @if (!store.canRead()) {
      <app-forbidden-pattern />
    } @else {
      <app-request-state
        [status]="store.status()"
        [error]="store.error()"
        [retryEligible]="store.retryEligible()"
        [loadingLabel]="copy.loading"
        (retry)="store.retry()"
      >
        <div class="grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-5)">
          @if (!store.canWrite()) {
            <app-inline-feedback
              data-tracker-read-only
              [tone]="'info'"
              [title]="copy.readOnly"
              [announcement]="'off'"
            />
          } @else {
            <app-desktop-required-notice class="empty:hidden" />
          }
          @if (store.notice(); as notice) {
            <app-tracker-consent-notice [notice]="notice" [canImport]="store.canImport()" />
          }
          @if (store.projectId(); as projectId) {
            @for (card of store.cards(); track card.provider) {
              <app-tracker-provider-card
                [card]="card"
                [projectId]="projectId"
                [canWrite]="store.canWrite()"
                (connect)="store.connect(card.provider)"
                (disconnect)="store.openDisconnect(card.provider)"
                (stale)="store.refresh()"
              />
            }
          }
        </div>
      </app-request-state>
    }
    <app-live-status [text]="store.announcement()" />
    @if (store.disconnectTarget(); as target) {
      <app-tracker-disconnect-dialog
        [provider]="target.provider"
        (dismissed)="closeDisconnect(target.provider, $event)"
      />
    }
  `,
})
export class TrackerIntegrationsPage {
  protected readonly store = inject(TrackerConnectionsStore);
  private readonly cardViews = viewChildren(TrackerProviderCardComponent);
  protected readonly copy = TRACKER_PAGE_COPY;

  constructor() {
    const route = inject(ActivatedRoute);
    const query = toSignal(route.queryParamMap, { requireSync: true })();
    const tracker = query.get('tracker');
    const consent = query.get('consent');
    this.store.receiveConsent(tracker, consent);
    if (tracker === null && consent === null) return;
    void inject(Router).navigate([], {
      relativeTo: route,
      queryParams: { tracker: null, consent: null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }

  protected closeDisconnect(provider: TrackerProviderId, gone: boolean): void {
    this.store.closeDisconnect();
    if (!gone) return;
    this.cardViews()
      .find((view) => view.card().provider === provider)
      ?.focus();
  }
}
