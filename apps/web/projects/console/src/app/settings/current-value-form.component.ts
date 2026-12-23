// The form of one settings group: its fields, its write-only secrets and the publish button.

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
  viewChildren,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import {
  createFormFeedback,
  FieldFeedbackComponent,
  FormErrorSummaryComponent,
} from '@web/shared/forms';

import type { SettingsSecretStatus } from '../api/operator-wire';
import { ReauthDialogComponent } from '../session/reauth-dialog.component';
import { SecretFieldComponent } from '../ui/secret-field.component';
import { secretRefusalText } from './publish-failure';
import {
  accepts,
  fieldDraft,
  fieldId,
  inForce,
  type SettingsField,
  type SettingsSecret,
} from './settings-group';
import type { SettingsStore } from './settings.store';

const UNSTORED: SettingsSecretStatus = { configured: false, rotatedAt: null };

@Component({
  selector: 'ops-current-value-form',
  imports: [
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    HlmButton,
    HlmCardImports,
    HlmInput,
    HlmLabel,
    ReauthDialogComponent,
    SecretFieldComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './current-value-form.component.html',
})
export class CurrentValueFormComponent {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  readonly store = input.required<SettingsStore>();
  /** 3 when the screen puts the card under a section heading. */
  readonly headingLevel = input<2 | 3>(2);
  private readonly secretFields = viewChildren(SecretFieldComponent);
  private readonly publishButton = viewChild<ElementRef<HTMLButtonElement>>('publish');
  /** Slots a submit attempt found empty although the first save needs them. */
  private readonly missing = signal<readonly string[]>([]);

  protected readonly titleId = computed(() => `current-value-title-${this.store().group.anchor}`);
  protected readonly summaryId = computed(() => `settings-errors-${this.store().group.anchor}`);

  protected readonly form = computed(() => {
    const { group } = this.store();
    const secrets = group.secrets ?? [];
    const feedback = createFormFeedback([
      ...group.fields.map((field) => ({
        id: fieldId(group, field.name),
        label: field.label,
        hint: field.hint,
        error: () => this.fieldProblem(field),
      })),
      ...secrets.map((secret) => ({
        id: fieldId(group, secret.name),
        label: secret.label,
        error: () => this.secretProblem(secret),
      })),
    ]);
    const rows = <T>(items: readonly T[], from: number) =>
      items.flatMap((item, index) => {
        const entry = feedback.fields[from + index];
        return entry === undefined ? [] : [{ item, feedback: entry }];
      });
    return {
      feedback,
      fields: rows(group.fields, 0),
      secrets: rows(secrets, group.fields.length),
    };
  });

  /** Nothing is configured at all, so the first save has to bring everything. */
  protected readonly unconfigured = computed(() => {
    const { group, current } = this.store();
    const view = current()?.view;
    return (
      group.fields.every((field) => fieldDraft(inForce(view, field.name)) === '') &&
      (group.secrets ?? []).every((secret) => !this.status(secret.name).configured)
    );
  });
  protected readonly activeRevision = computed(() => {
    const seq = this.store().current()?.view.revision.seq ?? 0;
    return $localize`:@@console.settings.revision-active:Revision ${seq}:revision: is active.`;
  });

  protected status(slot: string): SettingsSecretStatus {
    return this.store().current()?.view.secrets[slot] ?? UNSTORED;
  }

  protected firstSave(secret: SettingsSecret): boolean {
    return secret.required !== undefined && this.status(secret.name).rotatedAt === null;
  }

  protected sourceText(name: string): string | null {
    const { group, current } = this.store();
    const applied = current()?.view.applied[name];
    if (!group.namesSource || !applied || fieldDraft(applied.value) === '') return null;
    return applied.source === 'deployment'
      ? $localize`:@@console.settings.source-deployment:Value in use: from the deployment configuration.`
      : $localize`:@@console.settings.source-revision:Value in use: from the published revision.`;
  }

  protected dropped(slot: string): boolean {
    const store = this.store();
    return (
      store.droppedSlots().includes(slot) &&
      !store.publishing() &&
      !store.conflict() &&
      store.failure()?.reasons[`/secrets/${slot}`] === undefined
    );
  }

  protected typed(slot: string, has: boolean): void {
    this.store().noteTyped(slot, has);
    if (!has) return;
    this.missing.update((slots) => slots.filter((name) => name !== slot));
  }

  protected edit(name: string, event: Event): void {
    const { target } = event;
    if (target instanceof HTMLInputElement) this.store().edit(name, target.value);
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    const store = this.store();
    if (store.publishing()) return;
    const secrets = this.takeSecrets();
    // A server refusal of the last attempt must not block this one.
    store.clearFailure();
    if (!this.form().feedback.submit()) return;
    await store.publish(secrets);
    if (Object.keys(store.failure()?.reasons ?? {}).length > 0) {
      this.focusLater(() => this.document.getElementById(this.summaryId()));
    }
  }

  protected closeReauth(): void {
    this.store().closeReauth();
    this.focusLater(() => this.publishButton()?.nativeElement);
  }

  /** Empties every secret field, whatever becomes of the attempt. */
  private takeSecrets(): Record<string, string> {
    const slots = this.store().group.secrets ?? [];
    const written: Record<string, string> = {};
    this.secretFields().forEach((field, index) => {
      const slot = slots[index];
      const value = field.take();
      if (slot && value !== '') written[slot.name] = value;
    });
    this.missing.set(
      slots
        .filter((slot) => this.firstSave(slot) && !(slot.name in written))
        .map((slot) => slot.name),
    );
    this.store().noteTaken(Object.keys(written));
    return written;
  }

  private fieldProblem(field: SettingsField): string | null {
    const store = this.store();
    const refused = store.failure()?.reasons[`/fields/${field.name}`] !== undefined;
    return !refused && accepts(field, store.draft()[field.name] ?? '') ? null : field.invalid;
  }

  private secretProblem(secret: SettingsSecret): string | null {
    const reason = this.store().failure()?.reasons[`/secrets/${secret.name}`];
    if (reason !== undefined) return secretRefusalText(reason);
    return this.missing().includes(secret.name) ? (secret.required ?? null) : null;
  }

  private focusLater(target: () => HTMLElement | null | undefined): void {
    afterNextRender(() => target()?.focus(), { injector: this.injector });
  }
}
