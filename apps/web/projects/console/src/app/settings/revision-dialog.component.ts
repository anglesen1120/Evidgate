// One revision in full. Copying only fills the form: nothing is sent from here.

import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '@web/shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import type { SettingsHistoryItem } from '../api/operator-wire';
import { ActorComponent } from './actor.component';
import { shownValue, type SettingsGroup } from './settings-group';

@Component({
  selector: 'ops-revision-dialog',
  imports: [
    AbsoluteTimeComponent,
    ActorComponent,
    CopyableIdentifierComponent,
    HlmButton,
    HlmDialogImports,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="revision() ? 'open' : 'closed'"
      [autoFocus]="'[data-close]'"
      [restoreFocus]="false"
      [aria-modal]="true"
      (closed)="closed.emit()"
    >
      <hlm-dialog-content *hlmDialogPortal [size]="'md'" [showCloseButton]="false">
        @if (revision(); as item) {
          <hlm-dialog-header>
            <h2 hlmDialogTitle>{{ title() }}</h2>
          </hlm-dialog-header>
          <div
            role="group"
            aria-label="Revision details"
            i18n-aria-label="@@console.revision.details"
          >
            <dl
              class="m-0 grid grid-cols-[minmax(8rem,1fr)_minmax(0,2fr)] gap-x-(--eg-space-5) gap-y-(--eg-space-3) text-sm max-md:grid-cols-1 max-md:gap-y-(--eg-space-1) [&>dd]:m-0 [&>dd]:min-w-0 [&>dd]:wrap-anywhere max-md:[&>dd]:mb-(--eg-space-3) [&>dt]:text-xs [&>dt]:text-muted-foreground"
            >
              <dt i18n="@@console.revision.before">Before</dt>
              <dd>
                @if (item.before) {
                  @for (line of lines(item.before); track line) {
                    <code class="block">{{ line }}</code>
                  }
                } @else {
                  —
                }
              </dd>
              <dt i18n="@@console.revision.after">After</dt>
              <dd>
                @for (line of lines(item.after); track line) {
                  <code class="block">{{ line }}</code>
                }
              </dd>
              <dt i18n="@@console.revision.secrets">Changed secrets</dt>
              <dd>
                @for (slot of secrets(); track slot) {
                  <code class="block">{{ slot }}</code>
                } @empty {
                  <span i18n="@@console.revision.no-secrets">None</span>
                }
                @if (secrets().length > 0) {
                  <app-absolute-time [value]="item.createdAt" />
                }
              </dd>
              <dt i18n="@@console.revision.actor">Actor</dt>
              <dd><ops-actor [id]="item.actorId" /></dd>
              <dt i18n="@@console.revision.id">Revision id</dt>
              <dd>
                <app-copyable-identifier [value]="item.id" [truncate]="false" [label]="idLabel" />
              </dd>
              <dt i18n="@@console.revision.predecessor">Predecessor id</dt>
              <dd>
                <code>{{ shown(item.predecessorId) }}</code>
              </dd>
              <dt i18n="@@console.revision.previous-hash">Previous hash</dt>
              <dd>
                <code>{{ shown(item.previousHash) }}</code>
              </dd>
              <dt i18n="@@console.revision.new-hash">New hash</dt>
              <dd>
                <code>{{ shown(item.newHash) }}</code>
              </dd>
              <dt i18n="@@console.revision.request">Request id</dt>
              <dd>
                <code>{{ shown(item.requestId) }}</code>
              </dd>
            </dl>
          </div>
          <p class="m-0 text-xs text-muted-foreground" i18n="@@console.revision.copy-hint">
            Copy the non-secret values into the form, then publish them as a new revision.
          </p>
          <hlm-dialog-footer>
            <button
              type="button"
              hlmBtn
              data-close
              [variant]="'outline'"
              (click)="closed.emit()"
              i18n="@@console.revision.close"
            >
              Close
            </button>
            <button
              type="button"
              hlmBtn
              [variant]="'outline'"
              (click)="copyValues.emit(item)"
              i18n="@@console.revision.copy"
            >
              Copy these values into the form
            </button>
          </hlm-dialog-footer>
        }
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class RevisionDialogComponent {
  readonly group = input.required<SettingsGroup>();
  readonly revision = input.required<SettingsHistoryItem | null>();
  readonly closed = output<void>();
  readonly copyValues = output<SettingsHistoryItem>();
  protected readonly idLabel = $localize`:@@console.revision.id:Revision id`;
  protected readonly title = computed(
    () => $localize`:@@console.revision.title:Revision ${this.revision()?.seq ?? ''}:revision:`,
  );
  protected readonly secrets = computed(() =>
    (this.revision()?.changedSecrets ?? []).map(escapeFormatChars),
  );

  protected lines(values: Readonly<Record<string, unknown>>): string[] {
    return this.group().fields.map(
      (field) => `${field.name}: ${shownValue(field, values[field.name])}`,
    );
  }

  protected shown(value: string | null): string {
    return value === null ? '—' : escapeFormatChars(value);
  }
}
