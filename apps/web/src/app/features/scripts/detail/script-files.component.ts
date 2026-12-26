// The script dialog's "what the generator saw": the stored page outlines and screenshots, grouped
// by the steps bound on each page. Nothing of a file is read until it is asked for.
import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  LOCALE_ID,
  viewChild,
} from '@angular/core';
import { HlmButtonImports } from '@evidgate/ui/button';

import { KIND_LABELS, REASONS, RUN_FILES_COPY } from '../../../shared/run-files/run-files.copy';
import {
  EmptyPatternComponent,
  ErrorPatternComponent,
  ForbiddenPatternComponent,
  InlineFeedbackComponent,
} from '../../../shared/ui/states';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';
import { formatBytes } from '../../../shared/ui/values/format-bytes';
import { middleTruncate } from '../../../shared/ui/values/middle-truncate';
import { accessOf, type ScriptFile, type ScriptPageFiles } from '../data/script-files.model';
import { ScriptFilesStore, type ScriptFileRow } from '../data/script-files.store';
import {
  outlineRegionLabel,
  SCRIPT_FILE_PROBLEMS,
  SCRIPT_FILES_COPY,
  screenshotAlt,
  stepsLabel,
} from '../view/script-files.copy';

@Component({
  selector: 'app-script-files',
  imports: [
    HlmButtonImports,
    EmptyPatternComponent,
    ErrorPatternComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    LiveStatusComponent,
  ],
  providers: [ScriptFilesStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)', 'data-script-files': '' },
  templateUrl: './script-files.component.html',
})
export class ScriptFilesComponent {
  private readonly localeId = inject(LOCALE_ID);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly store = inject(ScriptFilesStore);
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');

  readonly projectId = input.required<string>();
  readonly scriptId = input.required<string>();

  protected readonly copy = SCRIPT_FILES_COPY;
  protected readonly runCopy = RUN_FILES_COPY;
  protected readonly problems = SCRIPT_FILE_PROBLEMS;
  protected readonly accessOf = accessOf;
  protected readonly stepsLabel = stepsLabel;
  protected readonly outlineRegionLabel = outlineRegionLabel;
  protected readonly screenshotAlt = screenshotAlt;

  /** The list's answer to "Check again": the asked file as it is now, if it is still listed. */
  private readonly answered = computed(() => {
    const id = this.store.rechecked();
    if (id === null || this.store.loading()) return null;
    const files = this.store.pages()?.flatMap((page) => page.files) ?? [];
    return { id, file: files.find((file) => file.artifact_id === id) ?? null };
  });

  protected readonly announcement = computed(() => {
    const file = this.answered()?.file;
    if (file && accessOf(file) === 'unchecked') return SCRIPT_FILES_COPY.stillWaiting;
    switch (this.store.announcement()) {
      case 'preparing':
        return RUN_FILES_COPY.preparing;
      case 'shown':
        return SCRIPT_FILES_COPY.shown;
      case 'downloaded':
        return RUN_FILES_COPY.downloaded;
      case null:
        return '';
    }
  });

  constructor() {
    this.store.connect(
      computed(() => ({ projectId: this.projectId(), scriptId: this.scriptId() })),
    );
    // A new state takes the "Check again" button away, and the focus with it: put it back on the
    // row, or on the heading when the row is gone too.
    afterRenderEffect(() => {
      const answer = this.answered();
      if (!answer || this.document.activeElement !== this.document.body) return;
      const row = this.host.nativeElement.querySelector<HTMLElement>(
        `[data-file-id="${answer.id}"]`,
      );
      const target = row?.querySelector<HTMLElement>('[data-file-show]') ?? row;
      (target ?? this.heading().nativeElement).focus();
    });
  }

  protected kindLabel(file: ScriptFile): string {
    // Named as the buttons name it: "accessibility snapshot" reads as a second picture.
    return file.kind === 'a11y_snapshot' ? SCRIPT_FILES_COPY.outlineKind : KIND_LABELS[file.kind];
  }

  protected size(file: ScriptFile): string | null {
    return file.bytes === null ? null : formatBytes(file.bytes, this.localeId);
  }

  protected withheldReason(file: ScriptFile): string {
    switch (accessOf(file)) {
      case 'deleted':
        return SCRIPT_FILES_COPY.removed;
      case 'flagged':
        return REASONS.flagged;
      case 'gated':
        return RUN_FILES_COPY.gated;
      default:
        return RUN_FILES_COPY.unavailable;
    }
  }

  protected row(file: ScriptFile): ScriptFileRow | undefined {
    return this.store.rows()[file.artifact_id];
  }

  protected showLabel(file: ScriptFile): string {
    const row = this.row(file);
    if (row?.busy && row.action === 'show') return RUN_FILES_COPY.preparingAction;
    if (file.kind === 'screenshot') {
      return row?.shown ? SCRIPT_FILES_COPY.hideScreenshot : SCRIPT_FILES_COPY.showScreenshot;
    }
    return row?.shown ? SCRIPT_FILES_COPY.hideOutline : SCRIPT_FILES_COPY.showOutline;
  }

  protected downloadLabel(file: ScriptFile): string {
    const row = this.row(file);
    return row?.busy && row.action === 'download'
      ? RUN_FILES_COPY.preparingAction
      : RUN_FILES_COPY.download;
  }

  /** A button's name starts with its visible words and then says which file it acts on. */
  protected actionName(label: string, file: ScriptFile, page: ScriptPageFiles): string {
    const id = middleTruncate(file.artifact_id, 13);
    return `${label}: ${this.kindLabel(file)} ${id}, ${stepsLabel(page.stepNos)}`;
  }

  protected toggle(file: ScriptFile): void {
    if (this.row(file)?.shown) this.store.hide(file.artifact_id);
    else void this.store.press(file, 'show');
  }
}
