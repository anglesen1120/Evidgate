import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  input,
  viewChild,
} from '@angular/core';
import { LoadingPatternComponent } from '../../../shared/ui/states/loading-pattern.component';
import { casePosition, RUN_CASE_COPY, RUN_CASE_LIST_COPY } from './manual-run.copy';
import type { ManualRunCaseView } from './manual-run.model';

/**
 * The pinned case one tester works through. Case text is user text: it is interpolated, never
 * parsed as markup, and isolated so bidi controls cannot reorder the page around it.
 */
@Component({
  selector: 'app-manual-run-case-view',
  imports: [LoadingPatternComponent],
  template: `
    <p class="m-0 text-sm text-muted-foreground" data-case-position>{{ positionText() }}</p>
    <h2 #heading tabindex="-1" class="m-0 text-lg font-semibold wrap-anywhere" data-case-heading>
      @if (view(); as current) {
        <bdi dir="auto">{{ current.case.title || listCopy.untitled }}</bdi>
      } @else {
        {{ copy.loading }}
      }
    </h2>
    @if (view(); as current) {
      @if (current.case.description; as description) {
        <p class="m-0 whitespace-pre-wrap wrap-anywhere">
          <bdi dir="auto">{{ description }}</bdi>
        </p>
      }
      <section class="grid min-w-0 gap-(--eg-space-2)">
        <h3 class="m-0 text-base font-semibold">{{ copy.preconditions }}</h3>
        @if (current.case.precondition; as precondition) {
          <p class="m-0 whitespace-pre-wrap wrap-anywhere" data-precondition>
            <bdi dir="auto">{{ precondition }}</bdi>
          </p>
        } @else {
          <p class="m-0 text-muted-foreground">{{ copy.noPreconditions }}</p>
        }
      </section>
      <section class="grid min-w-0 gap-(--eg-space-2)">
        <h3 class="m-0 text-base font-semibold">{{ copy.steps }}</h3>
        @if (current.case.steps.length) {
          <ol class="m-0 grid min-w-0 gap-(--eg-space-3) ps-(--eg-space-7)">
            @for (step of current.case.steps; track $index) {
              <li [value]="step.no" class="min-w-0 ps-(--eg-space-1)">
                <dl class="m-0 grid min-w-0 gap-(--eg-space-3) xl:grid-cols-2">
                  <div class="min-w-0">
                    <dt class="text-sm text-muted-foreground">{{ copy.action }}</dt>
                    <dd class="m-0 whitespace-pre-wrap wrap-anywhere">
                      <bdi dir="auto">{{ step.action }}</bdi>
                    </dd>
                    @if (step.data) {
                      <dt class="mt-(--eg-space-2) text-sm text-muted-foreground">
                        {{ copy.data }}
                      </dt>
                      <dd class="m-0 whitespace-pre-wrap wrap-anywhere">
                        <bdi dir="auto">{{ step.data }}</bdi>
                      </dd>
                    }
                  </div>
                  <div class="min-w-0">
                    <dt class="text-sm text-muted-foreground">{{ copy.expected }}</dt>
                    @if (step.expected.trim()) {
                      <dd class="m-0 whitespace-pre-wrap wrap-anywhere">
                        <bdi dir="auto">{{ step.expected }}</bdi>
                      </dd>
                    } @else {
                      <dd
                        class="m-0 text-muted-foreground"
                        data-expected-empty
                        i18n="@@authoring.editor.expected-empty"
                      >
                        No expected result yet
                      </dd>
                    }
                  </div>
                </dl>
              </li>
            }
          </ol>
        } @else {
          <p class="m-0 text-muted-foreground">{{ copy.noSteps }}</p>
        }
      </section>
    } @else {
      <app-loading-pattern [busy]="true" [label]="copy.loading" [announceProgress]="false" />
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4)' },
})
export class ManualRunCaseViewComponent {
  /** Null while the page holding this position has not arrived yet. */
  readonly view = input.required<ManualRunCaseView | null>();
  readonly position = input.required<number>();
  readonly total = input.required<number>();

  protected readonly copy = RUN_CASE_COPY;
  protected readonly listCopy = RUN_CASE_LIST_COPY;
  protected readonly positionText = computed(() => {
    const version = this.view()?.versionNo;
    return version === undefined ? '' : casePosition(this.position(), this.total(), version);
  });
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');

  focusHeading(): void {
    this.heading().nativeElement.focus();
  }
}
