import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmTableImports } from '@evidgate/ui/table';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import type { SettingsHistoryItem } from '../api/operator-wire';
import { ActorComponent } from './actor.component';
import { RevisionDialogComponent } from './revision-dialog.component';
import { editableFields, fieldId, shownValue } from './settings-group';
import type { SettingsStore } from './settings.store';

@Component({
  selector: 'ops-revision-history',
  imports: [
    AbsoluteTimeComponent,
    ActorComponent,
    HlmButton,
    HlmCardImports,
    HlmTableImports,
    RevisionDialogComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './revision-history.component.html',
})
export class RevisionHistoryComponent {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  readonly store = input.required<SettingsStore>();
  /** 3 when the screen puts the card under a section heading. */
  readonly headingLevel = input<2 | 3>(2);
  protected readonly heading = $localize`:@@console.history.title:Revision history`;
  protected readonly items = computed(() => this.store().history.items());
  protected readonly titleId = computed(() => `history-title-${this.store().group.anchor}`);
  protected readonly viewed = signal<SettingsHistoryItem | null>(null);
  private opener: HTMLElement | null = null;
  private readonly title = viewChild.required<ElementRef<HTMLElement>>('title');

  /** Nothing but the server's own first read: no operator has changed the group. */
  protected readonly untouched = computed(() => {
    const [first, ...rest] = this.items();
    return (
      rest.length === 0 &&
      this.store().history.nextCursor() === null &&
      (first === undefined || first.actorId === null)
    );
  });
  protected readonly shownCount = computed(() => {
    const count = this.items().length;
    return count === 1
      ? $localize`:@@console.history.shown-one:Showing 1 revision`
      : $localize`:@@console.history.shown:Showing ${count}:count: revisions`;
  });
  protected readonly caption = computed(
    () =>
      $localize`:@@console.history.caption:Revisions of ${this.store().group.id}:group:, newest first`,
  );

  protected change(item: SettingsHistoryItem): string {
    return editableFields(this.store().group)
      .map((field) => {
        const before =
          item.before === null ? '—' : shownValue(field, item.before[field.name]) || '—';
        return `${before} → ${shownValue(field, item.after[field.name]) || '—'}`;
      })
      .join(', ');
  }

  /** Which secrets a revision replaced, by the label the form gives them. */
  protected secretChange(item: SettingsHistoryItem): string | null {
    if (item.changedSecrets.length === 0) return null;
    const known = this.store().group.secrets ?? [];
    const names = item.changedSecrets.map(
      (slot) => known.find((secret) => secret.name === slot)?.label ?? escapeFormatChars(slot),
    );
    return $localize`:@@console.history.secret-changed:Secret changed: ${names.join(', ')}:names:`;
  }

  protected viewLabel(revision: number): string {
    return $localize`:@@console.history.view-label:View revision ${revision}:revision:`;
  }

  protected view(item: SettingsHistoryItem, event: Event): void {
    this.opener = event.currentTarget instanceof HTMLElement ? event.currentTarget : null;
    this.viewed.set(item);
  }

  protected close(): void {
    if (this.viewed() === null) return;
    this.viewed.set(null);
    this.focusLater(() => this.opener ?? this.title().nativeElement);
  }

  protected copy(item: SettingsHistoryItem): void {
    this.viewed.set(null);
    this.store().copy(item);
    const { group } = this.store();
    const [field] = editableFields(group);
    if (field) this.focusLater(() => this.document.getElementById(fieldId(group, field.name)));
  }

  private focusLater(target: () => HTMLElement | null): void {
    afterNextRender(() => target()?.focus(), { injector: this.injector });
  }
}
