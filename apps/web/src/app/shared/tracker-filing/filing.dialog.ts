// The one dialog that files a failed result. It is opened through the dialog service, so a page and
// the attempt inspector open it the same way; focus is placed per step and restored on close.
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  untracked,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import {
  HlmDialogFooter,
  HlmDialogHeader,
  HlmDialogService,
  HlmDialogTitle,
} from '@evidgate/ui/dialog';
import { BrnDialogRef, injectBrnDialogContext } from '@spartan-ng/brain/dialog';
import { SessionStore } from '../../core/session/session.store';
import type { FilingConnection, FilingSource } from './filing-model';
import { FilingStore, type FilingPhase } from './filing.store';
import { RetryAfterComponent } from '../ui/conflict';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import { InlineFeedbackComponent } from '../ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../ui/states/live-status.component';
import { LoadingPatternComponent } from '../ui/states/loading-pattern.component';
import { FilingPreviewComponent } from './filing-preview.component';
import { filingView, SENDING_COMMANDS, type FilingCommand } from './filing-view';
import * as copy from './filing.copy';

export interface FilingDialogInput {
  readonly projectId: string;
  readonly source: FilingSource;
  readonly connections: readonly FilingConnection[];
  /** Router commands of the tracker page; null when the viewer cannot open it. */
  readonly integrations: readonly string[] | null;
  /** Focused on close; `fallbackFocus` when it is gone or the screen is about to refresh. */
  readonly returnFocus: HTMLElement | null;
  readonly fallbackFocus: () => HTMLElement | null;
}

export interface FilingDialogResult {
  /** The result on screen is out of date. */
  readonly refresh: true;
}

export function openFilingDialog(
  dialogs: HlmDialogService,
  input: FilingDialogInput,
  refresh: () => void,
): BrnDialogRef<FilingDialogResult> {
  const ref = dialogs.open<FilingDialogResult, FilingDialogInput>(FilingDialog, {
    ariaLabel: copy.FILING_COPY.title,
    size: 'lg',
    autoFocus: 'dialog',
    restoreFocus: false,
    closeOnOutsidePointerEvents: false,
    disableClose: true,
    showCloseButton: false,
    context: input,
  });
  ref.closed$.subscribe((result) => {
    const stale = result?.refresh === true;
    const opener = !stale && input.returnFocus?.isConnected ? input.returnFocus : null;
    (opener ?? input.fallbackFocus())?.focus();
    if (stale) refresh();
  });
  return ref;
}

const BUTTON_CLASS = 'max-md:min-h-(--eg-control-touch) aria-disabled:opacity-50';

@Component({
  selector: 'app-filing-dialog',
  imports: [
    FilingPreviewComponent,
    HlmButton,
    HlmDialogFooter,
    HlmDialogHeader,
    HlmDialogTitle,
    InlineFeedbackComponent,
    LiveStatusComponent,
    LoadingPatternComponent,
    RetryAfterComponent,
    RouterLink,
  ],
  providers: [FilingStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 gap-(--eg-space-4) wrap-anywhere',
    'data-filing-dialog': '',
    '(keydown.escape)': 'escape($event)',
  },
  template: `
    <!-- The dialog recipe only bleeds direct children; these two sit inside this component. -->
    <header hlmDialogHeader class="-mx-(--eg-space-5)">
      <h2 hlmDialogTitle>{{ copy.title }}</h2>
    </header>
    @if (kind() === 'choose') {
      <p class="m-0">{{ copy.choose }}</p>
      <div class="grid gap-(--eg-space-3)">
        @for (connection of store.connections(); track connection.id) {
          <button
            #choice
            hlmBtn
            type="button"
            data-filing-connection
            [variant]="'outline'"
            class="w-full max-md:min-h-(--eg-control-touch)"
            (click)="store.choose(connection.id)"
          >
            {{ fileIn(connection) }}
          </button>
        }
      </div>
    } @else if (kind() === 'previewing') {
      <app-loading-pattern [label]="copy.building" [announceProgress]="false" />
    }
    @if (kind() === 'confirm' && changed()) {
      <div #warning tabindex="-1" class="outline-ring" data-filing-changed>
        <app-inline-feedback [tone]="'warning'" [title]="copy.changed" [announcement]="'off'" />
      </div>
    }
    @if (shownPreview(); as preview) {
      <app-filing-preview #previewBox tabindex="-1" class="outline-ring" [preview]="preview" />
    }
    @if (view().notice || view().retryAfter) {
      <div
        #message
        tabindex="-1"
        class="grid min-w-0 gap-(--eg-space-3) outline-ring"
        data-filing-message
      >
        @if (view().notice; as notice) {
          <app-inline-feedback
            [tone]="notice.tone"
            [title]="notice.title"
            [description]="notice.detail ?? undefined"
            [announcement]="'off'"
          >
            @if (notice.issue; as issue) {
              @if (issue.url; as url) {
                <a
                  hlmBtn
                  [variant]="'link'"
                  class="h-auto max-w-full justify-self-start p-0 whitespace-normal"
                  data-filing-issue-link
                  target="_blank"
                  [rel]="'noopener noreferrer'"
                  [href]="url"
                  >{{ openIssue(issue.key) }}</a
                >
              } @else if (issue.key) {
                <p class="m-0 font-mono select-all" data-filing-key>
                  <bdi>{{ issue.key }}</bdi>
                </p>
              }
            }
            @if (notice.integrations) {
              @if (integrations; as link) {
                <a
                  hlmBtn
                  [variant]="'link'"
                  class="h-auto justify-self-start p-0"
                  data-filing-integrations
                  [routerLink]="link"
                  (click)="close()"
                  >{{ copy.openIntegrations }}</a
                >
              } @else {
                <p class="m-0">{{ copy.askSomeone }}</p>
              }
            }
          </app-inline-feedback>
        }
        @if (view().retryAfter; as wait) {
          <app-retry-after
            [kind]="'rate_limited'"
            [retryAfterSeconds]="wait.seconds"
            [retryEligible]="store.retryReady() && !needsWide()"
            [busy]="store.busy()"
            (retry)="retry()"
          />
        }
      </div>
    }
    @if (needsWide()) {
      <p id="filing-narrow-reason" class="m-0 text-sm text-muted-foreground" data-filing-narrow>
        {{ copy.widerToSend }}
      </p>
    }
    <footer hlmDialogFooter class="-mx-(--eg-space-5)">
      <button
        #dismiss
        hlmBtn
        type="button"
        data-filing-close
        [variant]="'outline'"
        [class]="buttonClass"
        [attr.aria-disabled]="kind() === 'sending'"
        (click)="close()"
      >
        {{ dismissLabel() }}
      </button>
      @if (primary(); as button) {
        <button
          #act
          hlmBtn
          type="button"
          data-filing-primary
          [class]="buttonClass"
          [attr.aria-disabled]="button.disabled"
          [attr.aria-busy]="kind() === 'sending'"
          [attr.aria-describedby]="needsWide() ? 'filing-narrow-reason' : null"
          (click)="button.disabled || run(button.command)"
        >
          {{ button.label }}
        </button>
      }
    </footer>
    <app-live-status [text]="view().announcement" />
  `,
})
class FilingDialog {
  private readonly ref = inject<BrnDialogRef<FilingDialogResult>>(BrnDialogRef);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly viewport = inject(NarrowMutationPolicy);
  protected readonly store = inject(FilingStore);
  private readonly input = injectBrnDialogContext<FilingDialogInput>();

  protected readonly copy = copy.FILING_COPY;
  protected readonly buttonClass = BUTTON_CLASS;
  protected readonly integrations = this.input.integrations;

  private readonly choice = viewChild<ElementRef<HTMLElement>>('choice');
  private readonly warning = viewChild<ElementRef<HTMLElement>>('warning');
  private readonly previewBox = viewChild<string, ElementRef<HTMLElement>>('previewBox', {
    read: ElementRef,
  });
  private readonly message = viewChild<ElementRef<HTMLElement>>('message');
  private readonly dismiss = viewChild<ElementRef<HTMLElement>>('dismiss');
  private readonly act = viewChild<ElementRef<HTMLElement>>('act');

  protected readonly kind = computed(() => this.store.phase().kind);
  protected readonly changed = computed(() => {
    const phase = this.store.phase();
    return phase.kind === 'confirm' && phase.changed;
  });
  private readonly provider = computed(() => {
    const chosen = this.store.chosen();
    const found = this.store.connections().find((connection) => connection.id === chosen);
    return found?.provider ?? 'jira_cloud';
  });
  protected readonly view = computed(() =>
    filingView(this.store.phase(), this.provider(), this.store.unanswered()),
  );
  protected readonly shownPreview = computed(() =>
    this.kind() === 'confirm' || this.kind() === 'sending' ? this.store.preview() : null,
  );
  protected readonly needsWide = computed(() => {
    if (this.viewport.canMutate()) return false;
    const { action, retryAfter } = this.view();
    if (retryAfter) return this.kind() === 'send_failed';
    return action !== null && SENDING_COMMANDS[action] === true;
  });
  protected readonly primary = computed(() => {
    const name = copy.FILING_PROVIDER_NAMES[this.provider()];
    if (this.kind() === 'sending') {
      return { command: 'confirm' as const, label: copy.sendingTo(name), disabled: true };
    }
    const command = this.view().action;
    if (!command) return null;
    const labels: Readonly<Record<FilingCommand, string>> = {
      confirm: copy.createIn(name),
      checkAgain: this.copy.checkAgain,
      finishLink: this.copy.finishLink,
      tryPreview: this.copy.tryAgain,
      loadPreview: this.copy.loadPreview,
      closeRefresh: this.copy.closeRefresh,
    };
    return { command, label: labels[command], disabled: this.needsWide() };
  });
  protected readonly dismissLabel = computed(() => {
    const kind = this.kind();
    const cancels =
      kind === 'choose' || kind === 'previewing' || kind === 'confirm' || kind === 'sending';
    return cancels ? this.copy.cancel : this.copy.close;
  });

  constructor() {
    const { projectId, source, connections } = this.input;
    this.store.start(projectId, source, connections);
    // Each new phase is a step, even when it is the same kind as the last one seen. A result is
    // patched by its polls and link lookup, which must not move focus.
    const step = computed(() => (this.kind() === 'result' ? 'result' : this.store.phase()));
    effect(() => {
      step();
      untracked(() =>
        afterNextRender(() => this.focusStep(this.kind()), { injector: this.injector }),
      );
    });
    this.closeWithScope(projectId);
  }

  protected fileIn(connection: FilingConnection): string {
    return copy.fileIn(copy.FILING_PROVIDER_NAMES[connection.provider]);
  }

  protected openIssue(key: string | null): string {
    return copy.openIssue(key ?? this.copy.noKey, copy.FILING_PROVIDER_NAMES[this.provider()]);
  }

  protected run(command: FilingCommand): void {
    switch (command) {
      case 'confirm':
        void this.store.confirm();
        return;
      case 'checkAgain':
      case 'finishLink':
        void this.store.checkAgain();
        return;
      case 'tryPreview':
      case 'loadPreview':
        this.store.reloadPreview();
        return;
      case 'closeRefresh':
        this.ref.close({ refresh: true });
    }
  }

  protected retry(): void {
    if (this.kind() === 'preview_failed') {
      this.store.reloadPreview();
      return;
    }
    // A status-read retry removes its panel, and the focused button with it.
    if (this.kind() === 'result') this.message()?.nativeElement.focus();
    void this.store.retry();
  }

  /** A create call in flight keeps the dialog: its answer is the only record of what happened. */
  protected close(): void {
    if (this.kind() !== 'sending') this.ref.close();
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  private focusStep(kind: FilingPhase['kind']): void {
    switch (kind) {
      case 'choose':
        this.choice()?.nativeElement.focus();
        return;
      case 'previewing':
        this.dismiss()?.nativeElement.focus();
        return;
      case 'confirm':
        (this.warning() ?? this.previewBox())?.nativeElement.focus();
        return;
      case 'sending':
        // The pressed button stays; a retry panel that sent it is gone by now.
        if (!this.host.nativeElement.contains(document.activeElement)) {
          this.act()?.nativeElement.focus();
        }
        return;
      default:
        this.message()?.nativeElement.focus();
    }
  }

  /** Issue text does not outlive the session or the project it was read in. */
  private closeWithScope(projectId: string): void {
    const session = inject(SessionStore);
    inject(DestroyRef).onDestroy(session.onSessionEnd(() => this.ref.close()));
    effect(() => {
      if (session.currentProject()?.id !== projectId) untracked(() => this.ref.close());
    });
  }
}
