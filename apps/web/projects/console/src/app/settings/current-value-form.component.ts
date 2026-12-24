// The form of one settings group: its fields, its write-only secrets and the publish button, with the
// question asked first when what would be sent needs one.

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
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import {
  createFormFeedback,
  FieldFeedbackComponent,
  FormErrorSummaryComponent,
} from '@web/shared/forms';

import type { SettingsSecretStatus } from '../api/operator-wire';
import { ReauthDialogComponent } from '../session/reauth-dialog.component';
import { CommandDialogComponent } from '../ui/command-dialog.component';
import { SecretFieldComponent } from '../ui/secret-field.component';
import { secretRefusalText } from './publish-failure';
import {
  accepts,
  type Confirmation,
  draftValue,
  editableFields,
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
    CommandDialogComponent,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    HlmButton,
    HlmCardImports,
    HlmCheckbox,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    ReauthDialogComponent,
    SecretFieldComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0', '(window:pagehide)': 'drop()' },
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
  /** Slots submitted with nothing but spaces, which the server would read as "keep the old one". */
  private readonly blank = signal<readonly string[]>([]);
  private readonly checking = signal(false);
  /** Whether the last attempt carried a secret: the sign-in request says which it was. */
  protected readonly wroteSecret = signal(false);
  /** The secrets of the publish waiting for an answer; dropped on any other way out. */
  private held: Readonly<Record<string, string>> | null = null;
  protected readonly asking = signal<Confirmation | null>(null);
  protected readonly busy = computed(() => this.checking() || this.store().publishing());

  protected readonly titleId = computed(() => `current-value-title-${this.store().group.anchor}`);
  protected readonly summaryId = computed(() => `settings-errors-${this.store().group.anchor}`);

  protected readonly form = computed(() => {
    const { group } = this.store();
    const secrets = group.secrets ?? [];
    const feedback = createFormFeedback([
      ...group.fields.map((field) => ({
        id: fieldId(group, field.name),
        label: field.label,
        hint: shownHint(field),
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
      fields: rows(group.fields, 0).map((row) => ({
        ...row,
        choiceText: choiceText(row.item),
        hint: shownHint(row.item),
      })),
      secrets: rows(secrets, group.fields.length),
    };
  });

  /** Nothing is configured at all, so the first save has to bring everything. */
  protected readonly unconfigured = computed(() => {
    const { group, current } = this.store();
    const view = current()?.view;
    return (
      editableFields(group).every((field) => draftValue(field, inForce(view, field.name)) === '') &&
      (group.secrets ?? []).every((secret) => !this.status(secret.name).configured)
    );
  });
  protected readonly activeRevision = computed(() => {
    const seq = this.store().current()?.view.revision.seq ?? 0;
    return $localize`:@@console.settings.revision-active:Revision ${seq}:revision: is active.`;
  });

  private readonly consentLabel = $localize`:@@console.secret.consent-publish:Publish with the new secret`;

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
      !this.busy() &&
      this.asking() === null &&
      !store.conflict() &&
      store.failure()?.reasons[`/secrets/${slot}`] === undefined
    );
  }

  protected typed(slot: string, has: boolean): void {
    this.store().noteTyped(slot, has);
    if (!has) return;
    this.missing.update((slots) => slots.filter((name) => name !== slot));
    this.blank.update((slots) => slots.filter((name) => name !== slot));
  }

  protected edit(name: string, event: Event): void {
    const { target } = event;
    if (target instanceof HTMLInputElement) this.store().edit(name, target.value);
  }

  protected choose(name: string, value: unknown): void {
    if (typeof value === 'string') this.store().edit(name, value);
  }

  protected check(name: string, checked: boolean): void {
    this.store().edit(name, String(checked));
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    const store = this.store();
    if (this.busy() || this.asking() !== null) return;
    const secrets = this.takeSecrets();
    this.wroteSecret.set(Object.keys(secrets).length > 0);
    // A server refusal of the last attempt must not block this one.
    store.clearFailure();
    if (!this.form().feedback.submit()) return;
    const [slot] = store.group.secrets?.filter((secret) => secret.name in secrets) ?? [];
    if (!slot) {
      const view = store.current()?.view;
      const question = view && store.group.confirmation?.(view, store.draft());
      if (question) this.ask(secrets, question);
      else await this.send(secrets);
      return;
    }
    this.checking.set(true);
    const recent = await store.confirmRecentSignIn();
    this.checking.set(false);
    if (!recent) return;
    this.ask(secrets, { ...slot.consent, confirmLabel: this.consentLabel });
  }

  protected async confirm(): Promise<void> {
    const secrets = this.held;
    this.drop();
    if (!secrets) return;
    this.focusPublish();
    await this.send(secrets);
  }

  protected cancel(): void {
    this.drop();
    this.focusPublish();
  }

  protected drop(): void {
    this.held = null;
    this.asking.set(null);
  }

  protected closeReauth(): void {
    this.store().closeReauth();
    this.focusPublish();
  }

  private ask(secrets: Readonly<Record<string, string>>, question: Confirmation): void {
    this.held = secrets;
    this.asking.set(question);
  }

  private async send(secrets: Readonly<Record<string, string>>): Promise<void> {
    const store = this.store();
    await store.publish(secrets);
    if (Object.keys(store.failure()?.reasons ?? {}).length > 0) {
      this.focusLater(() => this.document.getElementById(this.summaryId()));
    }
  }

  private focusPublish(): void {
    // A quick refusal can open the sign-in dialog before this render: its focus must stand.
    this.focusLater(() => (this.store().reauth() ? null : this.publishButton()?.nativeElement));
  }

  /** Empties every secret field, whatever becomes of the attempt. */
  private takeSecrets(): Record<string, string> {
    const slots = this.store().group.secrets ?? [];
    const written: Record<string, string> = {};
    const blank: string[] = [];
    this.secretFields().forEach((field, index) => {
      const slot = slots[index];
      const value = field.take();
      if (!slot || value === '') return;
      if (value.trim() === '') blank.push(slot.name);
      else written[slot.name] = value;
    });
    this.blank.set(blank);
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
    const reason = store.failure()?.reasons[`/fields/${field.name}`];
    if (reason !== undefined) return field.refusal?.(reason) ?? field.invalid;
    return accepts(field, store.draft()[field.name] ?? '') ? null : field.invalid;
  }

  private secretProblem(secret: SettingsSecret): string | null {
    if (this.blank().includes(secret.name)) {
      return $localize`:@@console.secret.blank:What you typed is only spaces, so nothing was sent. Type the secret again.`;
    }
    const reason = this.store().failure()?.reasons[`/secrets/${secret.name}`];
    if (reason !== undefined) return secret.refusal?.(reason) ?? secretRefusalText(reason);
    return this.missing().includes(secret.name) ? (secret.required ?? null) : null;
  }

  private focusLater(target: () => HTMLElement | null | undefined): void {
    afterNextRender(() => target()?.focus(), { injector: this.injector });
  }
}

/** With nothing to choose from the field is read-only, and the hint says why instead. */
function shownHint(field: SettingsField): string | undefined {
  return field.kind === 'choice' && field.choices().length === 0 ? field.fixed : field.hint;
}

/** What the closed select reads for a value, offered or not. */
function choiceText(field: SettingsField): (value: string) => string {
  if (field.kind !== 'choice') return String;
  return (value) => (field.choices().includes(value) ? value : field.outside(value));
}
