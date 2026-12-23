import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  Injector,
  signal,
  viewChild,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmTableImports } from '@evidgate/ui/table';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';

import type { SettingsHistoryItem } from '../api/operator-wire';
import { ActorComponent } from './actor.component';
import { fieldId } from './current-value-form.component';
import { RevisionDialogComponent } from './revision-dialog.component';
import { fieldText } from './settings-group';
import { SettingsStore } from './settings.store';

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
  protected readonly store = inject(SettingsStore);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  protected readonly items = this.store.history.items;
  protected readonly viewed = signal<SettingsHistoryItem | null>(null);
  private opener: HTMLElement | null = null;
  private readonly title = viewChild.required<ElementRef<HTMLElement>>('title');

  /** Nothing but the server's own first read: no operator has changed the group. */
  protected readonly untouched = computed(() => {
    const [first, ...rest] = this.items();
    return (
      rest.length === 0 &&
      this.store.history.nextCursor() === null &&
      (first === undefined || first.actorId === null)
    );
  });
  protected readonly shownCount = computed(() => {
    const count = this.items().length;
    return count === 1
      ? $localize`:@@console.history.shown-one:Showing 1 revision`
      : $localize`:@@console.history.shown:Showing ${count}:count: revisions`;
  });
  protected readonly caption = $localize`:@@console.history.caption:Revisions of ${this.store.group.id}:group:, newest first`;

  protected change(item: SettingsHistoryItem): string {
    return this.store.group.fields
      .map((field) => {
        const before = item.before === null ? '—' : fieldText(item.before[field.name]);
        return `${before} → ${fieldText(item.after[field.name])}`;
      })
      .join(', ');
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
    this.store.copy(item);
    const [field] = this.store.group.fields;
    if (field) this.focusLater(() => this.document.getElementById(fieldId(field)));
  }

  private focusLater(target: () => HTMLElement | null): void {
    afterNextRender(() => target()?.focus(), { injector: this.injector });
  }
}
