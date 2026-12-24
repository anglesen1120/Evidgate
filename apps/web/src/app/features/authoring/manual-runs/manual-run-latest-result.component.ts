import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  LOCALE_ID,
  output,
} from '@angular/core';
import type { ManualResultDto, ManualResultFileDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { formatBytes } from '../generation/generation-attachment-models';
import type { DownloadProblem } from './manual-run-files.model';
import { MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';
import {
  fileDownloadName,
  RUN_FILE_COPY,
  RUN_RESULT_COPY,
  RUN_STATUS_TONES,
} from './manual-run.copy';
import { linkedFileState, type FileKind, type LinkedFileState } from './manual-run.model';

const KIND_TEXT: Readonly<Record<FileKind, string>> = {
  screenshot: RUN_FILE_COPY.screenshot,
  video: RUN_FILE_COPY.video,
  trace: RUN_FILE_COPY.trace,
};

const STATE_TEXT: Readonly<Record<LinkedFileState, string>> = {
  available: RUN_FILE_COPY.available,
  scanning: RUN_FILE_COPY.scanning,
  blocked: RUN_FILE_COPY.flagged,
  refused: RUN_FILE_COPY.refused,
  expired: RUN_FILE_COPY.gone,
  unfinished: RUN_FILE_COPY.unfinished,
};

interface LinkedRow {
  readonly id: string;
  readonly name: string;
  readonly kind: string;
  readonly size: string | null;
  readonly state: LinkedFileState;
}

/** The result that counts now. Earlier results are kept by the server and not shown here. */
@Component({
  selector: 'app-manual-run-latest-result',
  imports: [
    HlmButton,
    StatusPillComponent,
    InlineFeedbackComponent,
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
  ],
  template: `
    <h3 id="manual-run-latest-title" tabindex="-1" class="m-0 text-base font-semibold outline-ring">
      {{ copy.latest }}
    </h3>
    @if (result(); as current) {
      <app-status-pill [tone]="tones[current.status]" [label]="labels[current.status]" />
      <dl class="m-0 grid min-w-0 gap-(--eg-space-2) sm:grid-cols-2">
        <div class="min-w-0">
          <dt class="text-sm text-muted-foreground">{{ copy.executor }}</dt>
          <dd class="m-0 min-w-0">
            <app-copyable-identifier
              [value]="current.executed_by"
              [label]="copy.executorId"
              [compact]="true"
            />
          </dd>
        </div>
        <div class="min-w-0">
          <dt class="text-sm text-muted-foreground">{{ copy.executedAt }}</dt>
          <dd class="m-0"><app-absolute-time [value]="current.executed_at" /></dd>
        </div>
        @if (current.note) {
          <div class="min-w-0 sm:col-span-2">
            <dt class="text-sm text-muted-foreground">{{ copy.note }}</dt>
            <dd class="m-0 whitespace-pre-wrap wrap-anywhere" data-latest-note>
              <bdi dir="auto">{{ current.note }}</bdi>
            </dd>
          </div>
        }
      </dl>
      @if (rows().length) {
        <div class="grid min-w-0 gap-(--eg-space-2)">
          <h4 class="m-0 text-sm text-muted-foreground">{{ copy.files }}</h4>
          <ul class="m-0 grid min-w-0 list-none gap-(--eg-space-2) p-0">
            @for (row of rows(); track row.id) {
              <li
                class="flex min-w-0 flex-wrap items-center justify-between gap-(--eg-space-2) rounded-(--eg-radius-md) border border-border p-(--eg-space-3)"
                [attr.data-linked-file]="row.id"
                [attr.data-linked-state]="row.state"
              >
                <span class="grid min-w-0 gap-(--eg-space-1)">
                  <bdi class="font-medium wrap-anywhere">{{ row.name }}</bdi>
                  <span class="text-sm text-muted-foreground">
                    {{ row.kind }}
                    @if (row.size) {
                      · {{ row.size }}
                    }
                    · {{ states[row.state] }}
                  </span>
                </span>
                @if (downloadStarted() === row.id) {
                  <p class="m-0 text-sm text-muted-foreground" data-download-started>
                    {{ fileCopy.downloadStarted }}
                  </p>
                }
                @if (row.state === 'available' && canDownload()) {
                  <button
                    hlmBtn
                    type="button"
                    data-download
                    [variant]="'outline'"
                    class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
                    [attr.aria-disabled]="downloading() === row.id"
                    [attr.aria-label]="downloadName(row.name)"
                    (click)="downloading() === row.id || download.emit(row.id)"
                  >
                    {{ fileCopy.download }}
                  </button>
                } @else if (row.state === 'scanning') {
                  <button
                    hlmBtn
                    type="button"
                    data-refresh-case
                    [variant]="'outline'"
                    class="min-h-(--eg-control-touch)"
                    (click)="refresh.emit()"
                  >
                    {{ fileCopy.refreshCase }}
                  </button>
                }
              </li>
            }
          </ul>
        </div>
      }
      @if (problemText(); as message) {
        <app-inline-feedback data-download-problem [tone]="'destructive'" [title]="message">
          @if (downloadProblem()?.kind === 'not-ready') {
            <button
              hlmBtn
              type="button"
              [variant]="'outline'"
              class="mt-(--eg-space-2) min-h-(--eg-control-touch)"
              (click)="refresh.emit()"
            >
              {{ fileCopy.refreshCase }}
            </button>
          }
        </app-inline-feedback>
      }
    } @else {
      <app-status-pill [tone]="tones.not_executed" [label]="labels.not_executed" />
    }
    <ng-content />
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 justify-items-start gap-(--eg-space-2)',
    role: 'group',
    'aria-labelledby': 'manual-run-latest-title',
  },
})
export class ManualRunLatestResultComponent {
  private readonly locale = inject(LOCALE_ID);

  readonly result = input.required<ManualResultDto | null>();
  readonly canDownload = input.required<boolean>();
  readonly downloading = input<string | null>(null);
  readonly downloadProblem = input<DownloadProblem | null>(null);
  readonly downloadStarted = input<string | null>(null);
  readonly download = output<string>();
  readonly refresh = output<void>();

  protected readonly copy = RUN_RESULT_COPY;
  protected readonly fileCopy = RUN_FILE_COPY;
  protected readonly labels = MANUAL_RUN_STATUS_LABELS;
  protected readonly tones = RUN_STATUS_TONES;
  protected readonly states = STATE_TEXT;
  protected readonly downloadName = fileDownloadName;

  protected readonly rows = computed<readonly LinkedRow[]>(() =>
    (this.result()?.files ?? []).map((file: ManualResultFileDto) => ({
      id: file.artifact_id,
      name: file.file_name ? escapeFormatChars(file.file_name) : this.fileCopy.unnamed,
      kind: KIND_TEXT[file.kind],
      size: file.bytes === null ? null : formatBytes(file.bytes, this.locale),
      state: linkedFileState(file),
    })),
  );
  protected readonly problemText = computed(() => {
    const problem = this.downloadProblem();
    if (!problem) return null;
    if (problem.kind === 'sensitivity-forbidden') return this.fileCopy.sensitive;
    return problem.kind === 'not-ready'
      ? this.fileCopy.notAvailableYet
      : this.fileCopy.downloadFailed;
  });
}
