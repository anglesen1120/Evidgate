import { formatDate } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  input,
  LOCALE_ID,
  output,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import { rfc3339InstantMs } from '../../shared/time/rfc3339-instant';
import { shortDateFormat } from '../../shared/time/short-date-format';
import { StatusPillComponent, type StatusTone } from '../../shared/ui/chips/status-pill.component';
import { RetryAfterComponent } from '../../shared/ui/conflict';
import { DesktopMutationDirective } from '../../shared/ui/narrow/desktop-mutation.directive';
import { SectionHeaderImports } from '../../shared/ui/page-header';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import type { TrackerCard } from './tracker-connections.store';
import { TRACKER_PAGE_COPY, TRACKER_WITHDRAW_COPY } from './tracker-page.copy';
import { TRACKER_PROVIDER_NAMES } from './tracker-work.copy';
import { TrackerWorkComponent } from './tracker-work.component';
import { TrackerWriteBlockComponent } from './tracker-write-block.component';

type CardState = 'none' | 'active' | 'needs_reauth' | 'disconnected';

const PILLS: Readonly<Record<CardState, { readonly tone: StatusTone; readonly label: string }>> = {
  none: { tone: 'neutral', label: TRACKER_PAGE_COPY.statusNone },
  active: { tone: 'success', label: TRACKER_PAGE_COPY.statusActive },
  needs_reauth: { tone: 'warning', label: TRACKER_PAGE_COPY.statusReauth },
  disconnected: { tone: 'neutral', label: TRACKER_PAGE_COPY.statusDisconnected },
};

@Component({
  selector: 'app-tracker-provider-card',
  imports: [
    HlmButton,
    HlmCard,
    SectionHeaderImports,
    StatusPillComponent,
    InlineFeedbackComponent,
    RetryAfterComponent,
    DesktopMutationDirective,
    TrackerWorkComponent,
    TrackerWriteBlockComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section
      #panel
      hlmCard
      tabindex="-1"
      class="min-w-0 gap-(--eg-space-4) p-(--eg-space-5) wrap-anywhere focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring"
      [attr.aria-labelledby]="titleId()"
      [attr.data-tracker-card]="card().provider"
    >
      <app-section-header class="min-w-0" [title]="name()" [titleId]="titleId()">
        <app-status-pill
          appSectionHeaderActions
          data-tracker-state
          [tone]="pill().tone"
          [label]="pill().label"
        />
      </app-section-header>
      @if (state() === 'needs_reauth') {
        <app-inline-feedback
          data-tracker-reauth
          [tone]="'warning'"
          [title]="copy.needsReauth(name())"
          [announcement]="'off'"
        />
      } @else {
        <p class="m-0 text-sm text-muted-foreground" data-tracker-summary>{{ summary() }}</p>
      }
      @if (changed()) {
        <app-inline-feedback
          data-tracker-changed
          [tone]="'warning'"
          [title]="changedText()"
          [announcement]="'off'"
        />
      }
      @if (card().failure; as failure) {
        <div class="min-w-0" [attr.data-tracker-failure]="failure.kind">
          @if (failure.kind === 'throttled') {
            <app-retry-after
              [kind]="'rate_limited'"
              [retryAfterSeconds]="failure.retryAfterSeconds"
              [retryEligible]="card().retryReady"
              [busy]="card().busy"
              (retry)="retryConnect()"
            />
          } @else if (failure.kind === 'forbidden') {
            <app-inline-feedback
              [tone]="'destructive'"
              [title]="copy.forbidden(card().provider)"
              [announcement]="'off'"
            />
          } @else if (failure.kind === 'provider_unavailable') {
            <app-inline-feedback
              [tone]="'warning'"
              [title]="copy.notSetUp(name())"
              [announcement]="'off'"
            />
          } @else if (failure.kind === 'connection_exists') {
            <app-inline-feedback
              [tone]="'info'"
              [title]="copy.alreadyConnected(name())"
              [announcement]="'off'"
            />
          } @else {
            <app-inline-feedback
              [tone]="'destructive'"
              [title]="copy.openFailed(name())"
              [announcement]="'off'"
            />
          }
        </div>
      }
      @if (live(); as connection) {
        <app-tracker-work
          [projectId]="projectId()"
          [connectionId]="connection.id"
          [provider]="card().provider"
          [connectionState]="connection.state"
          [canWrite]="canWrite()"
          (connectionStale)="stale.emit()"
        />
      }
      @if (writable(); as connection) {
        <app-tracker-write-block
          [provider]="card().provider"
          [allowed]="connection.capabilities.create_issue"
          [canWrite]="canWrite()"
        />
      }
      @if (canWrite()) {
        <div *appDesktopMutation class="flex min-w-0 flex-wrap gap-(--eg-space-3)">
          @if (connectLabel(); as label) {
            <button
              #connectButton
              hlmBtn
              type="button"
              data-tracker-connect
              [variant]="state() === 'needs_reauth' ? 'default' : 'outline'"
              class="h-auto min-h-(--eg-control-touch) max-w-full whitespace-normal"
              [attr.aria-disabled]="card().busy || !card().retryReady"
              (click)="connect.emit()"
            >
              {{ card().busy ? copy.opening(name()) : label }}
            </button>
          }
          @if (live()) {
            <button
              hlmBtn
              type="button"
              data-tracker-disconnect
              [variant]="'ghost'"
              class="h-auto min-h-(--eg-control-touch) max-w-full whitespace-normal"
              (click)="disconnect.emit()"
            >
              {{ copy.disconnect }}
            </button>
          }
        </div>
      }
    </section>
  `,
})
export class TrackerProviderCardComponent {
  private readonly locale = inject(LOCALE_ID);
  private readonly panel = viewChild.required<ElementRef<HTMLElement>>('panel');
  private readonly connectButton = viewChild<ElementRef<HTMLElement>>('connectButton');

  readonly card = input.required<TrackerCard>();
  readonly projectId = input.required<string>();
  readonly canWrite = input.required<boolean>();
  /** A withdraw found this connection changed; the page's live region already says it. */
  readonly changed = input.required<boolean>();
  readonly connect = output<void>();
  readonly disconnect = output<void>();
  readonly stale = output<void>();

  protected readonly copy = TRACKER_PAGE_COPY;
  protected readonly name = computed(() => TRACKER_PROVIDER_NAMES[this.card().provider]);
  protected readonly titleId = computed(() => `tracker-${this.card().provider}-title`);
  protected readonly state = computed<CardState>(() => this.card().connection?.state ?? 'none');
  protected readonly pill = computed(() => PILLS[this.state()]);
  protected readonly changedText = computed(() => TRACKER_WITHDRAW_COPY.changed(this.name()));
  /** The connection the work section and Disconnect act on. */
  protected readonly live = computed(() => {
    const connection = this.card().connection;
    return connection && connection.state !== 'disconnected'
      ? { id: connection.id, state: connection.state }
      : null;
  });
  /** The connection whose issue creation can be allowed or withdrawn. */
  protected readonly writable = computed(() => {
    const connection = this.card().connection;
    return connection?.state === 'active' ? connection : null;
  });
  protected readonly summary = computed(() => {
    const connection = this.card().connection;
    if (!connection) return this.copy.notConnected(this.name());
    if (connection.state === 'disconnected') return this.copy.disconnected;
    const instant = rfc3339InstantMs(connection.created_at);
    const date =
      instant === null
        ? connection.created_at
        : formatDate(instant, shortDateFormat(this.locale), this.locale, 'UTC');
    return this.copy.connectedSince(date);
  });
  protected readonly connectLabel = computed(() => {
    switch (this.state()) {
      case 'none':
        return this.copy.connect(this.name());
      case 'needs_reauth':
        return this.copy.reconnect(this.name());
      case 'disconnected':
        return this.copy.connectAgain(this.name());
      case 'active':
        return null;
    }
  });

  focus(): void {
    this.panel().nativeElement.focus();
  }

  /** The Retry panel unmounts while the request runs; Connect stays, so focus moves there. */
  protected retryConnect(): void {
    this.connectButton()?.nativeElement.focus();
    this.connect.emit();
  }
}
