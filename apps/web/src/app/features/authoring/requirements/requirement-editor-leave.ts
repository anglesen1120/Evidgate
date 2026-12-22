import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, inject, Injectable } from '@angular/core';
import type { ActivatedRouteSnapshot, CanDeactivateFn } from '@angular/router';
import { BrnDialogRef } from '@spartan-ng/brain/dialog';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports, HlmDialogService } from '@evidgate/ui/dialog';
import { firstValueFrom } from 'rxjs';

/** What the guard needs from the editor store, which only the page's injector can reach. */
export interface UnsavedRequirement {
  dirty(): boolean;
  conflict(): unknown;
  discardDraft(): void;
}

@Component({
  selector: 'app-requirement-leave-dialog',
  imports: [HlmButton, HlmDialogImports],
  template: `
    <header hlmDialogHeader>
      <h2 hlmDialogTitle i18n="@@authoring.editor.leave-title">Discard unsaved changes?</h2>
      <p hlmDialogDescription i18n="@@authoring.editor.leave-description">
        Your draft is only in this tab. Leaving discards it without saving a version.
      </p>
    </header>
    <footer hlmDialogFooter>
      <button
        hlmBtn
        type="button"
        class="max-lg:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
        [variant]="'outline'"
        data-leave-cancel
        (click)="ref.close(false)"
        i18n="@@authoring.editor.keep-editing"
      >
        Keep editing
      </button>
      <button
        hlmBtn
        type="button"
        class="max-lg:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
        [variant]="'destructive'"
        data-leave-discard
        (click)="ref.close(true)"
        i18n="@@authoring.editor.discard"
      >
        Discard and leave
      </button>
    </footer>
  `,
  host: { class: 'contents' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementLeaveDialogComponent {
  protected readonly ref = inject<BrnDialogRef<boolean>>(BrnDialogRef);
}

@Injectable({ providedIn: 'root' })
export class RequirementLeaveState {
  private readonly dialogs = inject(HlmDialogService);
  private editor: UnsavedRequirement | null = null;
  private released = false;
  private pending: Promise<boolean> | null = null;

  constructor() {
    // Held here rather than on the editor: the draft survives while another panel is shown.
    const view = inject(DOCUMENT).defaultView;
    const warn = (event: BeforeUnloadEvent): void => {
      if (!this.editor?.dirty()) return;
      event.preventDefault();
      event.returnValue = '';
    };
    view?.addEventListener('beforeunload', warn);
    inject(DestroyRef).onDestroy(() => view?.removeEventListener('beforeunload', warn));
  }

  attach(editor: UnsavedRequirement): void {
    this.editor = editor;
  }

  detach(): void {
    this.editor = null;
  }

  /** Runs the editor's own navigation, which carries the draft along instead of losing it. */
  async release<T>(navigate: () => Promise<T>): Promise<T> {
    this.released = true;
    try {
      return await navigate();
    } finally {
      this.released = false;
    }
  }

  confirmLeave(): Promise<boolean> {
    const editor = this.editor;
    if (this.released || !editor?.dirty()) return Promise.resolve(true);
    // The conflict dialog already asks what to do with the draft.
    if (editor.conflict()) return Promise.resolve(false);
    // A second navigation while the question is open takes the same answer.
    return (this.pending ??= this.ask(editor));
  }

  private async ask(editor: UnsavedRequirement): Promise<boolean> {
    const ref = this.dialogs.open<boolean>(RequirementLeaveDialogComponent, {
      role: 'alertdialog',
      autoFocus: '[data-leave-cancel]',
      showCloseButton: false,
      size: 'md',
    });
    const discard = (await firstValueFrom(ref.closed$, { defaultValue: false })) === true;
    this.pending = null;
    if (discard) editor.discardDraft();
    return discard;
  }
}

/** The part of a URL that names the draft; panels and filters of one requirement share it. */
function draftTarget(url: string): string {
  const parsed = new URL(url, 'http://route.invalid');
  return parsed.pathname.endsWith('/new')
    ? `${parsed.pathname}?${parsed.searchParams.get('parent') ?? ''}`
    : parsed.pathname;
}

export const requirementsUnsavedGuard: CanDeactivateFn<unknown> = async (
  _component,
  route,
  current,
  next,
) => {
  const leave = inject(RequirementLeaveState);
  if (draftTarget(current.url) === draftTarget(next.url)) return true;
  const allowed = await leave.confirmLeave();
  const stays = (snapshot: ActivatedRouteSnapshot): boolean =>
    snapshot.routeConfig === route.routeConfig || snapshot.children.some(stays);
  if (allowed && !stays(next.root)) leave.detach();
  return allowed;
};
