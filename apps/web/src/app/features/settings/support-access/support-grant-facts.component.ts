import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import type { SupportGrant } from '@evidgate/sdk';
import { HlmIcon } from '@evidgate/ui/icon';
import { SessionStore } from '../../../core/session/session.store';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { scopeText } from './support-access.copy';

/** What a grant allows, shown identically on the list and in the decision dialog. */
@Component({
  selector: 'app-support-grant-facts',
  imports: [AbsoluteTimeComponent, CopyableIdentifierComponent, HlmIcon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <dl class="hlm-field-grid sm:[--hlm-field-columns:2]">
      @if (organization(); as name) {
        <div class="hlm-field-wide" data-support-organization>
          <dt i18n="@@settings.support.organization">Organization</dt>
          <dd>
            <bdi>{{ escape(name) }}</bdi>
          </dd>
        </div>
      }
      <div class="hlm-field-wide" data-support-operator>
        <dt i18n="@@settings.support.operator">Operator</dt>
        <dd>
          @if (copyable()) {
            <app-copyable-identifier
              [value]="grant().operator_user_id"
              [label]="operatorLabel"
              [truncate]="false"
            />
          } @else {
            <code class="font-mono"
              ><bdi>{{ escape(grant().operator_user_id) }}</bdi></code
            >
          }
        </dd>
      </div>
      <div class="hlm-field-wide" data-support-projects>
        <dt i18n="@@settings.support.projects">Projects</dt>
        <dd>
          @if (projects().length > 0) {
            <ul class="m-0 grid list-none gap-1 p-0">
              @for (project of projects(); track project.id) {
                <li>
                  @if (project.name; as name) {
                    <bdi>{{ name }}</bdi>
                  } @else {
                    <code class="font-mono"
                      ><bdi>{{ project.id }}</bdi></code
                    >
                  }
                </li>
              }
            </ul>
          } @else {
            <span i18n="@@settings.support.no-projects">No project named</span>
          }
        </dd>
      </div>
      <div class="hlm-field-wide" data-support-scopes>
        <dt i18n="@@settings.support.scopes">What this allows</dt>
        <dd>
          <ul class="m-0 grid list-none gap-2 p-0">
            @for (item of scopes(); track item.scope) {
              <li [attr.data-support-scope]="item.scope">
                @if (item.unknown) {
                  <span class="flex min-w-0 items-start gap-2 text-destructive">
                    <hlm-icon name="lucideTriangleAlert" aria-hidden="true" />
                    <span
                      ><code class="font-mono"
                        ><bdi>{{ escape(item.scope) }}</bdi></code
                      >: {{ item.text }}</span
                    >
                  </span>
                } @else {
                  {{ item.text }}
                }
              </li>
            }
          </ul>
        </dd>
      </div>
      <div class="hlm-field-wide" data-support-reason>
        <dt i18n="@@settings.support.reason">Reason given</dt>
        <dd class="whitespace-pre-wrap">
          <bdi>{{ escape(grant().reason) }}</bdi>
        </dd>
      </div>
      <div data-support-expires>
        <dt i18n="@@settings.support.expires">Access ends</dt>
        <dd><app-absolute-time [value]="grant().expires_at" /></dd>
      </div>
      <div>
        <dt i18n="@@settings.support.requested-at">Requested</dt>
        <dd><app-absolute-time [value]="grant().created_at" /></dd>
      </div>
      @if (grant().approved_at; as at) {
        <div>
          <dt i18n="@@settings.support.approved-at">Approved</dt>
          <dd><app-absolute-time [value]="at" /></dd>
        </div>
      }
      @if (grant().revoked_at; as at) {
        <div>
          <dt i18n="@@settings.support.revoked-at">Revoked</dt>
          <dd><app-absolute-time [value]="at" /></dd>
        </div>
      }
    </dl>
  `,
})
export class SupportGrantFactsComponent {
  private readonly session = inject(SessionStore);
  readonly grant = input.required<SupportGrant>();
  readonly organization = input<string | null>(null);
  /** The dialog keeps its body free of controls so Cancel receives the initial focus. */
  readonly copyable = input(true);
  protected readonly escape = escapeFormatChars;
  protected readonly operatorLabel = $localize`:@@settings.support.operator-id:Operator id`;
  protected readonly projects = computed(() => {
    const known = new Map(this.session.projects().map((project) => [project.id, project.name]));
    return this.grant().project_ids.map((id) => {
      const name = known.get(id);
      return { id, name: name === undefined ? null : escapeFormatChars(name) };
    });
  });
  protected readonly scopes = computed(() =>
    this.grant().scopes.map((scope) => scopeText(scope, this.grant().project_ids.length > 0)),
  );
}
