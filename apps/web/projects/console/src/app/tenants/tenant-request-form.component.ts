// Ask an organization's administrator for time-limited support access.

import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  inject,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import {
  createFormFeedback,
  FieldFeedbackComponent,
  FormErrorSummaryComponent,
} from '@web/shared/forms';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { SessionStore } from '../session/session.store';
import { SignInAgainComponent } from '../session/sign-in-again.component';
import { BannerComponent } from '../ui/banner.component';
import { BILLING_WRITE, PROJECT_READ, type Scope, USAGE_READ } from './grant-state';
import { GrantsStore } from './grants.store';
import {
  expiresError,
  MAX_HOURS,
  MAX_PROJECTS,
  MAX_REASON,
  needsProjects,
  orgError,
  projectsError,
  reasonError,
  scopeError,
} from './request-draft';
import type { RequestField } from './request-refusal';
import { RequestStore } from './request.store';

@Component({
  selector: 'ops-tenant-request-form',
  imports: [
    BannerComponent,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    FormsModule,
    HlmButton,
    HlmCardImports,
    HlmCheckbox,
    HlmInput,
    HlmLabel,
    SignInAgainComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './tenant-request-form.component.html',
})
export class TenantRequestFormComponent {
  private readonly session = inject(SessionStore);
  private readonly grants = inject(GrantsStore);
  protected readonly store = inject(RequestStore);
  private readonly orgInput = viewChild<ElementRef<HTMLInputElement>>('orgInput');

  protected readonly scopes: readonly { readonly scope: Scope; readonly label: string }[] = [
    {
      scope: PROJECT_READ,
      label: $localize`:@@console.tenants.scope-project:project:read — read projects`,
    },
    {
      scope: USAGE_READ,
      label: $localize`:@@console.tenants.scope-usage:usage:read — read usage`,
    },
    {
      scope: BILLING_WRITE,
      label: $localize`:@@console.tenants.scope-billing:billing:write — change the organization’s plan`,
    },
  ];
  protected readonly maxReason = MAX_REASON;
  protected readonly heading = $localize`:@@console.tenants.request-title:Request support access`;
  protected readonly legend = $localize`:@@console.tenants.scope-legend:Scope`;
  protected readonly problemHeading = $localize`:@@console.tenants.not-filed-title:The request was not confirmed`;

  protected readonly feedback = createFormFeedback([
    this.field('org', $localize`:@@console.tenants.column-id:Organization id`, () =>
      orgError(this.store.draft().orgId),
    ),
    this.field('scopes', this.legend, () => scopeError(this.store.draft().scopes)),
    this.field(
      'projects',
      $localize`:@@console.tenants.projects-label:Project ids, one per line (1 to ${MAX_PROJECTS}:count:)`,
      () => projectsError(this.store.draft()),
      $localize`:@@console.tenants.projects-hint:Take the ids from the customer’s support request; the console cannot list projects before access is approved.`,
    ),
    this.field(
      'reason',
      $localize`:@@console.tenants.reason-label:Reason (up to ${MAX_REASON}:count: characters)`,
      () => reasonError(this.store.draft().reason),
      $localize`:@@console.tenants.reason-hint:The organization’s administrator reads this. Do not paste keys or passwords.`,
    ),
    this.field(
      'expires',
      $localize`:@@console.tenants.expires-label:Expires (UTC, at most ${MAX_HOURS}:hours: hours from now)`,
      () => expiresError(this.store.draft().expires, (instant) => this.session.msUntil(instant)),
    ),
  ]);
  protected readonly org = this.feedback.fields[0]!;
  protected readonly scope = this.feedback.fields[1]!;
  protected readonly projects = this.feedback.fields[2]!;
  protected readonly reason = this.feedback.fields[3]!;
  protected readonly expires = this.feedback.fields[4]!;

  protected readonly withProjects = computed(() => needsProjects(this.store.draft().scopes));

  focus(): void {
    this.orgInput()?.nativeElement.focus();
  }

  protected async submit(): Promise<void> {
    if (this.store.busy() || !this.feedback.submit()) return;
    const filed = await this.store.submit();
    if (filed) await this.grants.filed(filed.id);
    // A refusal pinned on a field is announced and focused like any other field error.
    else if (Object.keys(this.store.problem()?.fields ?? {}).length > 0) this.feedback.submit();
    // Unconfirmed: the list shows whether the request is there.
    else if (this.store.problem() !== null) await this.grants.load();
  }

  private field(name: RequestField, label: string, error: () => string | null, hint?: string) {
    return {
      id: `tenants-request-${name}`,
      label,
      ...(hint === undefined ? {} : { hint }),
      error: () => this.store.problem()?.fields[name] ?? error(),
    };
  }
}
