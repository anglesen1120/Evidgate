import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  input,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import type { TrackerBugDto, TrackerItemLinkDto } from '@evidgate/sdk';
import { isApiRequestError } from '../../../core/http/api-error';
import type { OpenBugs } from '../../tracker-bugs/open-bugs.store';
import { StatusPillComponent } from '../chips/status-pill.component';
import { InlineFeedbackComponent } from '../states/inline-feedback.component';
import { RequestStateComponent } from '../states/request-state.component';
import { escapeFormatChars } from '../values/ref-name-display';
import { bugStateOf } from './bug-state';
import { bugLabel, BUG_NOTICES, BUG_REFUSALS, moreLinked, OPEN_BUGS_COPY } from './open-bugs.copy';
import { OpenBugsPickerComponent } from './open-bugs-picker.component';

let nextBlock = 0;

/** The open bugs of one test case. Renders nothing for a caller who may not read them. */
@Component({
  selector: 'app-open-bugs-block',
  imports: [
    HlmButton,
    HlmDialogImports,
    InlineFeedbackComponent,
    OpenBugsPickerComponent,
    RequestStateComponent,
    StatusPillComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  templateUrl: './open-bugs-block.component.html',
})
export class OpenBugsBlockComponent {
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly bugs = input.required<OpenBugs>();
  /** Where the block's heading sits in the outline of the view that places it. */
  readonly headingLevel = input<2 | 3>(3);

  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  protected readonly headingId = `open-bugs-heading-${nextBlock++}`;
  protected readonly copy = OPEN_BUGS_COPY;
  /** Where focus goes once the confirmation has closed. */
  private returnTo: string | null = null;

  protected readonly rows = computed(() =>
    this.bugs()
      .items()
      .map((link) => ({
        link,
        key: escapeFormatChars(link.bug.key),
        title:
          link.bug.title === null || link.bug.title === undefined
            ? null
            : escapeFormatChars(link.bug.title),
        state: bugStateOf(link.bug),
        openName: bugLabel(link.bug.key, 'open'),
        unlinkName: bugLabel(link.bug.key, 'unlink'),
      })),
  );
  protected readonly loadFailure = computed(() => {
    const error = this.bugs().links.error();
    return isApiRequestError(error) ? error.error : null;
  });
  protected readonly ui = computed(() => this.bugs().ui());
  protected readonly notice = computed(() => {
    const notice = this.ui().notice;
    return notice ? BUG_NOTICES[notice] : '';
  });
  protected readonly refusal = computed(() => {
    const refusal = this.ui().refusal;
    return refusal ? BUG_REFUSALS[refusal] : null;
  });
  protected readonly more = computed(() => moreLinked(this.bugs().items().length));
  protected readonly confirmingKey = computed(() =>
    escapeFormatChars(this.ui().confirming?.bug.key ?? ''),
  );

  protected openPicker(): void {
    this.bugs().openPicker();
  }

  protected closePicker(): void {
    this.bugs().closePicker();
    this.focusSoon('[data-open-bugs-link]');
  }

  protected async link(bug: TrackerBugDto): Promise<void> {
    if (await this.bugs().link(bug)) this.focusSoon('[data-open-bugs-link]');
  }

  protected ask(link: TrackerItemLinkDto): void {
    this.returnTo = `[data-unlink="${link.link_id}"]`;
    this.bugs().askUnlink(link);
  }

  protected async confirmUnlink(): Promise<void> {
    // The row disappears, so the heading takes focus once the dialog is gone.
    const previous = this.returnTo;
    this.returnTo = null;
    if (!(await this.bugs().unlink())) this.returnTo = previous;
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.bugs().cancelUnlink();
  }

  protected restoreFocus(): void {
    const target = this.returnTo
      ? this.host.nativeElement.querySelector<HTMLElement>(this.returnTo)
      : null;
    (target ?? this.heading()?.nativeElement)?.focus();
  }

  private focusSoon(selector: string): void {
    afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(selector)?.focus(), {
      injector: this.injector,
    });
  }
}
