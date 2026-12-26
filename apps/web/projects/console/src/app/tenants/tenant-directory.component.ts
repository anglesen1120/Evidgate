// The organization directory as served, and the field that opens one organization by its id.

import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { FieldFeedbackComponent, createFormFeedback } from '@web/shared/forms';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';
import { CopyableIdentifierComponent } from '@web/shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmTableImports } from '@evidgate/ui/table';

import { LoadFailureComponent } from '../settings/load-failure.component';
import { shortOrgId } from '../shell/support-access';
import { BannerComponent } from '../ui/banner.component';
import { DirectoryStore } from './directory.store';
import { orgError } from './request-draft';

@Component({
  selector: 'ops-tenant-directory',
  imports: [
    BannerComponent,
    CopyableIdentifierComponent,
    FieldFeedbackComponent,
    FormsModule,
    HlmButton,
    HlmCardImports,
    HlmInput,
    HlmLabel,
    HlmTableImports,
    LoadFailureComponent,
    LoadingPatternComponent,
    RouterLink,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './tenant-directory.component.html',
})
export class TenantDirectoryComponent {
  private readonly router = inject(Router);
  protected readonly store = inject(DirectoryStore);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');

  /** Leaving a screen the account may not read. */
  readonly back = output<void>();

  protected readonly typed = signal('');
  protected readonly feedback = createFormFeedback([
    {
      id: 'tenants-open-id',
      label: $localize`:@@console.tenants.open-label:Open an organization by its id`,
      hint: $localize`:@@console.tenants.open-hint:Paste one id. An id that does not exist looks the same as one without a support grant.`,
      error: () => orgError(this.typed()),
    },
  ]);
  protected readonly field = this.feedback.fields[0]!;

  protected readonly idColumn = $localize`:@@console.tenants.column-id:Organization id`;
  protected readonly statusColumn = $localize`:@@console.tenants.column-status:Status`;
  protected readonly idShort = $localize`:@@console.tenants.column-id-short:Id`;
  protected readonly context = $localize`:@@console.tenants.directory-title:Organization directory`;

  protected readonly rows = computed(() =>
    (this.store.rows() ?? []).map(({ id, status, selfSignedUp }) => ({
      id,
      selfSignedUp,
      status: escapeFormatChars(status),
      openLabel: $localize`:@@console.tenants.open-row:Open organization ending ${shortOrgId(id)}:org:`,
    })),
  );
  protected readonly switchedOff = computed(() => this.store.error()?.code === 'operator_data_off');

  /** A page button can disappear with the page it led from, so focus goes to the panel. */
  private turned = false;

  constructor() {
    afterRenderEffect(() => {
      if (this.store.loading() || !this.turned) return;
      this.turned = false;
      this.focus();
    });
  }

  focus(): void {
    this.heading()?.nativeElement.focus();
  }

  /** The button that asks leaves with the failure; the panel's heading outlasts it. */
  protected retry(): void {
    this.focus();
    void this.store.retry();
  }

  protected turn(to: 'next' | 'previous'): void {
    this.turned = true;
    void this.store[to]();
  }

  protected open(): void {
    if (!this.feedback.submit()) return;
    const id = this.typed().trim().toLowerCase();
    this.typed.set('');
    this.feedback.reset();
    void this.router.navigate(['/tenants', id]);
  }
}
