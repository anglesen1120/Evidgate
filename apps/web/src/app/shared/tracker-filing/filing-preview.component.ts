import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { FilingPreview } from './filing-model';
import { escapeInvisibleChars } from '../ui/values/ref-name-display';
import { FILING_COPY, FILING_PROVIDER_NAMES, previewLead } from './filing.copy';

/**
 * Exactly what the tracker receives, in full: nothing truncated or collapsed, invisible characters
 * made visible, and every value interpolated as text (no markup of the result is ever rendered).
 */
@Component({
  selector: 'app-filing-preview',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4)' },
  template: `
    <p class="m-0">{{ lead() }}</p>
    <section class="grid min-w-0 gap-(--eg-space-2)">
      <h3 class="eg-type-subsection-title text-muted-foreground">{{ copy.titleHeading }}</h3>
      <p class="m-0 whitespace-pre-wrap wrap-anywhere" data-filing-title>
        <bdi dir="auto">{{ shown().title }}</bdi>
      </p>
    </section>
    <section class="grid min-w-0 gap-(--eg-space-2)">
      <h3 class="eg-type-subsection-title text-muted-foreground">{{ copy.descriptionHeading }}</h3>
      <div
        class="grid min-w-0 gap-(--eg-space-3) rounded-(--eg-radius-md) border border-border bg-(--eg-surface-raised) p-(--eg-space-4)"
        data-filing-description
      >
        @if (shown().blocks; as blocks) {
          @for (block of blocks; track $index) {
            @if (block.kind === 'heading') {
              <h4 class="eg-type-subsection-title whitespace-pre-wrap wrap-anywhere">
                <bdi dir="auto">{{ block.text }}</bdi>
              </h4>
            } @else {
              <p class="m-0 whitespace-pre-wrap wrap-anywhere">
                <bdi dir="auto">{{ block.text }}</bdi>
              </p>
            }
          }
        } @else {
          <p class="m-0 font-mono whitespace-pre-wrap wrap-anywhere" data-filing-raw>
            <bdi dir="auto">{{ shown().raw }}</bdi>
          </p>
        }
      </div>
    </section>
    <section class="grid min-w-0 gap-(--eg-space-2)">
      <h3 class="eg-type-subsection-title text-muted-foreground">{{ copy.linkHeading }}</h3>
      <p class="m-0 font-mono wrap-anywhere" data-filing-link>
        <bdi dir="auto">{{ shown().link }}</bdi>
      </p>
    </section>
    @if (shown().escaped) {
      <p class="m-0 text-sm text-muted-foreground" data-filing-escaped>{{ copy.invisible }}</p>
    }
  `,
})
export class FilingPreviewComponent {
  readonly preview = input.required<FilingPreview>();

  protected readonly copy = FILING_COPY;
  protected readonly lead = computed(() =>
    previewLead(FILING_PROVIDER_NAMES[this.preview().provider]),
  );
  protected readonly shown = computed(() => {
    const preview = this.preview();
    let escaped = false;
    const visible = (value: string, keepBreaks: boolean): string => {
      const text = escapeInvisibleChars(value, keepBreaks);
      escaped ||= text !== value;
      return text;
    };
    const title = visible(preview.title, false);
    const blocks =
      preview.blocks?.map((block) => ({ kind: block.kind, text: visible(block.text, true) })) ??
      null;
    const raw = blocks ? '' : visible(preview.description, true);
    const link = visible(preview.evidenceUrl, false);
    return { title, blocks, raw, link, escaped };
  });
}
