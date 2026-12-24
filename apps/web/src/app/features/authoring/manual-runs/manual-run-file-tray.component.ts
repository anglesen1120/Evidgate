import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  input,
  LOCALE_ID,
  output,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { formatBytes } from '../generation/generation-attachment-models';
import { MANUAL_RUN_COPY } from './manual-runs.copy';
import { KEY_LABELS } from './manual-run-shortcuts';
import {
  fileCancelName,
  fileProblemText,
  fileProgressName,
  fileRemoveName,
  fileRetryName,
  RUN_FILE_COPY,
} from './manual-run.copy';
import type { FileItem, FilePhase } from './manual-run.model';

const PHASE_TEXT: Readonly<Record<FilePhase, string>> = {
  selecting: RUN_FILE_COPY.preparing,
  uploading: RUN_FILE_COPY.uploading,
  scanning: RUN_FILE_COPY.checking,
  ready: RUN_FILE_COPY.ready,
  refused: RUN_FILE_COPY.refused,
  failed: RUN_FILE_COPY.failed,
  expired: RUN_FILE_COPY.expired,
  unavailable: RUN_FILE_COPY.unavailable,
};

const RETRYABLE: Readonly<Partial<Record<FilePhase, true>>> = {
  failed: true,
  expired: true,
  unavailable: true,
};

interface TrayRow {
  readonly file: FileItem;
  readonly name: string;
  readonly size: string;
  readonly state: string;
  readonly problem: string | null;
  readonly uploading: boolean;
  readonly retryable: boolean;
}

/** The files the next result of this case will carry; names are user text. */
@Component({
  selector: 'app-manual-run-file-tray',
  imports: [HlmButton],
  template: `
    <h3 #heading tabindex="-1" id="manual-run-tray-title" class="m-0 text-base font-semibold">
      {{ copy.tray }}
    </h3>
    <input
      #chooser
      type="file"
      multiple
      class="sr-only"
      tabindex="-1"
      aria-hidden="true"
      data-file-input
      (change)="choose(chooser)"
    />
    <div class="flex flex-wrap items-center gap-(--eg-space-2)">
      <button
        #addButton
        hlmBtn
        type="button"
        data-add-files
        [variant]="'outline'"
        class="min-h-(--eg-control-touch) gap-(--eg-space-2) aria-disabled:opacity-50"
        [attr.aria-disabled]="disabled()"
        [attr.aria-keyshortcuts]="showKeys() ? 'A' : null"
        (click)="open()"
      >
        {{ copy.add }}
        @if (showKeys()) {
          <kbd
            aria-hidden="true"
            class="rounded-(--eg-radius-sm) border border-border px-(--eg-space-1) font-mono text-xs"
            >{{ attachKey }}</kbd
          >
        }
      </button>
    </div>
    @if (limitNotice()) {
      <p class="m-0 text-sm text-(--eg-danger-fg)" data-file-limit>{{ copy.limit }}</p>
    }
    @if (rows().length) {
      <ul class="m-0 grid min-w-0 list-none gap-(--eg-space-2) p-0">
        @for (row of rows(); track row.file.localId) {
          <li
            class="grid min-w-0 gap-(--eg-space-1) rounded-(--eg-radius-md) border border-border p-(--eg-space-3)"
            [attr.data-file]="row.file.localId"
            [attr.data-phase]="row.file.phase"
          >
            <div class="flex min-w-0 flex-wrap items-baseline justify-between gap-(--eg-space-2)">
              <bdi class="min-w-0 font-medium wrap-anywhere" data-file-name>{{ row.name }}</bdi>
              <span class="text-sm text-muted-foreground tabular-nums">{{ row.size }}</span>
            </div>
            <p class="m-0 text-sm" data-file-state>
              {{ row.state }}
              @if (row.problem) {
                <span class="text-(--eg-danger-fg)" data-file-problem>{{ row.problem }}</span>
              }
            </p>
            @if (row.uploading) {
              <progress
                class="w-full"
                max="100"
                [attr.value]="row.file.progress"
                [attr.aria-label]="progressName(row.name)"
              ></progress>
            }
            <div class="flex flex-wrap gap-(--eg-space-2)">
              @if (row.retryable) {
                <button
                  hlmBtn
                  type="button"
                  data-file-retry
                  [variant]="'outline'"
                  class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
                  [attr.aria-disabled]="disabled()"
                  [attr.aria-label]="retryName(row.name)"
                  (click)="disabled() || retry.emit(row.file.localId)"
                >
                  {{ retryLabel }}
                </button>
              }
              <button
                #removeButton
                hlmBtn
                type="button"
                data-file-remove
                [variant]="'ghost'"
                class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
                [attr.aria-disabled]="disabled()"
                [attr.aria-label]="row.uploading ? cancelName(row.name) : removeName(row.name)"
                (click)="discard(row.file.localId, $index)"
              >
                {{ row.uploading ? copy.cancel : copy.remove }}
              </button>
            </div>
          </li>
        }
      </ul>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 gap-(--eg-space-2)',
    role: 'group',
    'aria-labelledby': 'manual-run-tray-title',
    '(dragover)': 'allowDrop($event)',
    '(drop)': 'drop($event)',
  },
})
export class ManualRunFileTrayComponent {
  private readonly locale = inject(LOCALE_ID);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly files = input.required<readonly FileItem[]>();
  readonly disabled = input(false);
  readonly limitNotice = input(false);
  readonly showKeys = input(true);
  readonly add = output<File[]>();
  readonly remove = output<string>();
  readonly retry = output<string>();

  protected readonly copy = RUN_FILE_COPY;
  protected readonly attachKey = KEY_LABELS.attach;
  protected readonly retryLabel = MANUAL_RUN_COPY.retry;
  protected readonly removeName = fileRemoveName;
  protected readonly cancelName = fileCancelName;
  protected readonly retryName = fileRetryName;
  protected readonly progressName = fileProgressName;
  protected readonly rows = computed<readonly TrayRow[]>(() =>
    this.files().map((file) => ({
      file,
      name: escapeFormatChars(file.name),
      size: formatBytes(file.bytes, this.locale),
      state:
        file.phase === 'ready' && file.scanPending ? this.copy.scanPending : PHASE_TEXT[file.phase],
      problem: file.problem ? fileProblemText(file.problem.reason) : null,
      uploading: file.phase === 'uploading',
      retryable: RETRYABLE[file.phase] === true,
    })),
  );

  private readonly chooser = viewChild.required<ElementRef<HTMLInputElement>>('chooser');
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  private readonly addButton = viewChild.required<ElementRef<HTMLButtonElement>>('addButton');

  /** Opens the file chooser; the button and the attach key share it. */
  open(): void {
    if (!this.disabled()) this.chooser().nativeElement.click();
  }

  focusHeading(): void {
    this.heading().nativeElement.focus();
  }

  protected choose(input: HTMLInputElement): void {
    const chosen = Array.from(input.files ?? []);
    input.value = '';
    if (chosen.length && !this.disabled()) this.add.emit(chosen);
  }

  protected allowDrop(event: DragEvent): void {
    if (!this.disabled()) event.preventDefault();
  }

  protected drop(event: DragEvent): void {
    event.preventDefault();
    const dropped = Array.from(event.dataTransfer?.files ?? []);
    if (dropped.length && !this.disabled()) this.add.emit(dropped);
  }

  /** The removed row takes its button with it: focus moves to the next row's, else "Add files". */
  protected discard(localId: string, index: number): void {
    if (this.disabled()) return;
    this.remove.emit(localId);
    afterNextRender(
      () => {
        const buttons =
          this.host.nativeElement.querySelectorAll<HTMLButtonElement>('[data-file-remove]');
        const next = buttons[Math.min(index, buttons.length - 1)];
        (next ?? this.addButton().nativeElement).focus();
      },
      { injector: this.injector },
    );
  }
}
