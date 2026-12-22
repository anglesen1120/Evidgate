import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { DesktopMutationDirective } from '../../shared/ui/narrow/desktop-mutation.directive';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { importVerdict, TrackerImportStore } from './tracker-import.store';

/** The running totals of an import and, when it stopped early, the way to go on. */
@Component({
  selector: 'app-tracker-import-result',
  imports: [DesktopMutationDirective, HlmButton, InlineFeedbackComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-3)' },
  template: `
    @let copy = store.copy().result;
    <h4 #heading tabindex="-1" class="m-0 text-sm font-semibold wrap-anywhere">{{ copy.title }}</h4>
    @if (verdict(); as verdict) {
      <app-inline-feedback
        data-verdict
        [tone]="verdict.tone"
        [title]="verdict.title"
        [description]="verdict.reason ?? undefined"
        [announcement]="'off'"
      />
    }
    <dl class="m-0 grid min-w-0 grid-cols-2 gap-(--eg-space-3) text-sm md:grid-cols-3">
      @for (count of counts(); track count.id) {
        <div class="grid min-w-0 gap-(--eg-space-1)" [attr.data-count]="count.id">
          <dt class="text-muted-foreground wrap-anywhere">{{ count.label }}</dt>
          <dd class="m-0 text-base font-semibold tabular-nums">{{ count.value }}</dd>
        </div>
      }
    </dl>
    @if (actions() && next() === 'continue') {
      <button
        *appDesktopMutation
        hlmBtn
        data-continue
        type="button"
        class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
        [attr.aria-disabled]="store.blocked()"
        (click)="continueImport()"
      >
        {{ store.pending() === 'continue' ? store.copy().preview.importing : copy.continueImport }}
      </button>
    } @else if (actions() && next() === 'restart') {
      <button
        *appDesktopMutation
        hlmBtn
        data-start-again
        type="button"
        [variant]="'outline'"
        class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
        [attr.aria-disabled]="store.blocked()"
        (click)="startAgain()"
      >
        {{ copy.startAgain }}
      </button>
    }
  `,
})
export class TrackerImportResultComponent {
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly store = inject(TrackerImportStore);
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');

  /** False once the connection can no longer import; the totals stay readable. */
  readonly actions = input(true);

  protected readonly verdict = computed(() => {
    const result = this.store.result();
    return result ? importVerdict(result, this.store.copy()) : null;
  });
  protected readonly next = computed(() => {
    const result = this.store.result();
    if (!result?.partial) return null;
    if (result.nextCursor !== null) return 'continue';
    return result.stopReason === 'parent_overflow' ? null : 'restart';
  });
  protected readonly counts = computed(() => {
    const result = this.store.result();
    if (!result) return [];
    const copy = this.store.copy().result;
    const counts = [
      { id: 'read', label: copy.read, value: result.read },
      { id: 'created', label: copy.created, value: result.created },
      { id: 'updated', label: copy.updated, value: result.updated },
      { id: 'unchanged', label: copy.unchanged, value: result.unchanged },
      { id: 'skipped', label: copy.skipped, value: result.skipped },
      { id: 'tracker_items', label: copy.trackerItems, value: result.trackerItems },
    ];
    if (result.parentsUnresolved > 0) {
      const value = result.parentsUnresolved;
      counts.push({ id: 'parents', label: copy.parentsUnresolved, value });
    }
    return counts;
  });

  constructor() {
    afterRenderEffect(() => {
      this.store.result();
      if (this.store.takeFocus('result')) this.heading().nativeElement.focus();
    });
  }

  protected continueImport(): void {
    if (this.policy.allowsMutation()) void this.store.continueImport();
  }

  protected startAgain(): void {
    if (this.policy.allowsMutation()) void this.store.runImport();
  }
}
