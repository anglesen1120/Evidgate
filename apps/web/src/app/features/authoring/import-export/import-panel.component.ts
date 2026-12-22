import { rowsDuringFetch } from '../../../shared/ui/data-table/rows-during-fetch';
import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DOCUMENT } from '@angular/common';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { focusRefusalHeading } from '../../../shared/a11y/step-focus';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ImportHistoryTableComponent } from './import-history-table.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { SessionStore } from '../../../core/session/session.store';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { NumberValueComponent } from '../../../shared/ui/values/number-value.component';
import {
  IMPEX_COPY,
  importProblemTarget,
  importReason,
  importRowLabel,
} from './import-export.copy';
import { IMPORT_COLUMNS, type ImportFormat } from './local-file-preview';
import { ImportPreviewComponent } from './import-preview.component';
import { ImportStore } from './import.store';

@Component({
  selector: 'app-authoring-import-panel',
  imports: [
    FieldHintComponent,
    FormsModule,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    ImportHistoryTableComponent,
    DataTablePagerComponent,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    FormErrorSummaryComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    SectionHeaderComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    CopyableIdentifierComponent,
    NumberValueComponent,
    ImportPreviewComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './import-panel.component.html',
  host: { class: 'grid min-w-0 gap-(--eg-space-6)', '(focusin)': 'rememberFocus($event)' },
})
export class ImportPanelComponent {
  protected readonly store = inject(ImportStore);
  protected readonly session = inject(SessionStore);
  private readonly policy = inject(NarrowMutationPolicy);
  private readonly document = inject(DOCUMENT);
  protected readonly copy = IMPEX_COPY;
  protected readonly formats: readonly ImportFormat[] = ['csv', 'json', 'xlsx', 'markdown'];
  protected readonly feedback = signal(createFormFeedback([]));
  protected readonly local = computed(() =>
    this.store.local.hasValue() ? this.store.local.value() : null,
  );
  protected readonly localMessage = computed(() => {
    if (this.store.local.error()) return this.copy.localUnreadable;
    switch (this.local()?.issue) {
      case 'xlsx':
        return this.copy.xlsxPreview;
      case 'markdown':
        return this.copy.markdownPreview;
      case 'display-cap':
        return this.copy.displayCap;
      case 'header':
      case 'unreadable':
        return this.copy.localUnreadable;
      default:
        return null;
    }
  });
  private readonly previewRows = viewChild(ImportPreviewComponent);
  private readonly filePicker = viewChild<ElementRef<HTMLInputElement>>('filePicker');
  private readonly snapshot = viewChild<ElementRef<HTMLElement>>('snapshot');
  private readonly desktopNotice = viewChild(DesktopRequiredNoticeComponent, { read: ElementRef });
  private focused: HTMLElement | null = null;
  protected readonly columns = IMPORT_COLUMNS;
  protected readonly capDetails = computed(() =>
    (this.store.work().error?.details ?? []).filter(
      (detail) => typeof detail.limit === 'number' || typeof detail.actual === 'number',
    ),
  );
  protected readonly headerRefused = computed(
    () => this.store.work().error?.details.some((detail) => detail.path === '/header') ?? false,
  );
  protected readonly history = computed(() => this.store.historyDisplay());
  private readonly historyScope = computed(
    () => {
      const work = this.store.work();
      return this.store.canReadHistory() && work.file && work.project
        ? { file: work.file, project: work.project, batch: work.committed?.batch_id }
        : null;
    },
    { equal: (a, b) => a?.file === b?.file && a?.project === b?.project && a?.batch === b?.batch },
  );
  protected readonly historyRows = rowsDuringFetch(
    this.historyScope,
    this.store.history.isLoading,
    () => this.history()?.page?.items ?? [],
  );
  protected readonly report = computed(
    () => this.store.work().committed ?? this.store.work().report,
  );
  /** A refused Markdown/extension pairing never left the browser: one message says so. */
  protected readonly markdownMismatch = computed(
    () => this.store.work().error?.code === 'markdown_mismatch',
  );
  /** Markdown has no local rows, so its table waits for the server report or refused lines. */
  protected readonly hasPreviewTable = computed(
    () =>
      this.store.work().format !== 'markdown' ||
      this.report() !== null ||
      (this.store.work().error?.details ?? []).some((detail) => (detail.index ?? 0) > 0),
  );
  protected readonly requirementsImport = computed(() => {
    if (this.store.work().format === 'markdown') return true;
    const rows = this.report()?.rows ?? [];
    return rows.length > 0 && rows.every((row) => row.kind === 'requirement');
  });
  private readonly previewRegion = viewChild<ElementRef<HTMLElement>>('previewRegion');
  private readonly successRegion = viewChild<ElementRef<HTMLElement>>('successRegion');
  private readonly refusalRegion = viewChild<ElementRef<HTMLElement>>('refusalRegion');
  private readonly focusOutcome = signal(false);
  protected readonly unfocusedSuccess = signal(false);
  protected readonly successTitle = computed(() => {
    const result = this.store.work().committed;
    if (!result) return '';
    return result.batch_id === null ? this.copy.noOp : this.copy.success;
  });

  constructor() {
    focusRefusalHeading({
      request: this.focusOutcome,
      heading: computed(() =>
        this.store.work().error
          ? this.refusalRegion()
          : (this.successRegion() ?? this.previewRegion()),
      ),
      afterRender: true,
    });
    afterRenderEffect(() => {
      if (!this.policy.narrow()) return;
      const target = this.focused;
      if (target && !target.isConnected && this.document.activeElement === this.document.body) {
        const notice: unknown = this.desktopNotice()?.nativeElement;
        const next =
          this.snapshot()?.nativeElement ?? (notice instanceof HTMLElement ? notice : null);
        next?.focus();
      }
    });
  }

  rememberFocus(event: FocusEvent): void {
    const target = event.target;
    this.focused =
      target instanceof HTMLElement && target.closest('[data-import-mutation]') ? target : null;
  }

  chooseFile(): void {
    if (this.store.canWrite() && this.policy.allowsMutation() && !this.store.work().pending) {
      this.filePicker()?.nativeElement.click();
    }
  }

  protected readonly formatLabel = (format: string): string =>
    format === 'markdown' ? 'Markdown' : format.toUpperCase();

  protected pick(event: Event): void {
    const input = event.target;
    if (!(input instanceof HTMLInputElement)) return;
    this.store.selectFile(input.files?.item(0) ?? null);
    this.feedback.set(createFormFeedback([]));
    input.value = '';
  }

  protected async submit(event?: Event, confirm = false, retry = false): Promise<void> {
    event?.preventDefault();
    this.unfocusedSuccess.set(false);
    if (retry) await this.store.retry();
    else if (confirm) await this.store.confirm();
    else await this.store.preview();
    const error = this.store.work().error;
    const groups = new Map<string, { label: string; messages: string[] }>();
    const sourceLines = this.store.work().format === 'markdown';
    for (const detail of this.markdownMismatch() ? [] : (error?.details ?? [])) {
      // Index 0 refuses the whole file (nothing to import in it): there is no row or line to open.
      const index = typeof detail.index === 'number' && detail.index > 0 ? detail.index : null;
      const id = index ? importProblemTarget(index, detail.path) : 'import-file-refusal';
      const label = index ? importRowLabel(index, detail.path, sourceLines) : this.copy.file;
      const group = groups.get(id) ?? { label, messages: [] };
      group.messages.push(importReason(detail.reason));
      groups.set(id, group);
    }
    const entries = [...groups].map(([id, group]) => ({
      id,
      label: group.label,
      error: () => group.messages.join('; '),
    }));
    const feedback = createFormFeedback(entries);
    this.feedback.set(feedback);
    feedback.submit();
    // The pressed control is disabled or removed by the outcome; a refusal list takes focus itself.
    if (entries.length > 0) return;
    if (this.pressedControlHeld()) this.focusOutcome.set(true);
    else this.unfocusedSuccess.set(true);
  }

  /** Not every browser focuses a clicked button, so the last preview may still hold focus. */
  private pressedControlHeld(): boolean {
    const active = this.document.activeElement;
    return (
      !active ||
      active === this.document.body ||
      active === this.previewRegion()?.nativeElement ||
      !!active.closest('[data-import-mutation]')
    );
  }

  protected revealProblem(event: MouseEvent): void {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)
      return;
    const target = event.target;
    if (!(target instanceof Element)) return;
    const match = /^#import-row-(\d+)-([a-z_]+)$/.exec(
      target.closest('a')?.getAttribute('href') ?? '',
    );
    if (!match?.[1]) return;
    event.preventDefault();
    this.previewRows()?.reveal(Number(match[1]), '/' + match[2]);
  }
}
