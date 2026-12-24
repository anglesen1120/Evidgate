import { LoadingPatternComponent } from '../../../shared/ui/states/loading-pattern.component';
import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import type { MembershipView, RoleView } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmTableImports, type DataTableColumnWidth } from '@evidgate/ui/table';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmAlert } from '@evidgate/ui/alert';
import { DataTableValueComponent } from '../../../shared/ui/data-table/data-table-value.component';
import { MEMBERS_COPY } from './member-list.component';
import { memberRoleLabel } from './member-role-label';

// Columns may wrap between words, so nine roles fit a wide container without sideways scrolling.
const ROLE_HEADER_WIDTH: DataTableColumnWidth = {
  min: 'min-content',
  preferred: '1%',
  max: 'none',
};
// Leave body inline size responsive so the narrow full-record alternative can fill its row.
const ROLE_VALUE_WIDTH: DataTableColumnWidth = { min: '0px', max: 'none' };

@Component({
  selector: 'app-role-matrix',
  imports: [
    LoadingPatternComponent,
    HlmButton,
    HlmTableImports,
    HlmCardImports,
    HlmAlert,
    DataTableValueComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: '@container block min-w-0' },
  template: `
    @if (matrix().columns.length) {
      <section hlmCard class="min-w-0 gap-0 rounded-xl p-0">
        <div hlmCardHeader class="border-b border-border p-(--eg-space-5) md:p-(--eg-space-6)">
          @if (headingLevel() === 2) {
            <h2 hlmCardTitle [size]="subsectionHeadingSize" class="m-0">{{ copy.matrix }}</h2>
          } @else {
            <h3 hlmCardTitle [size]="subsectionHeadingSize" class="m-0">{{ copy.matrix }}</h3>
          }
          <p class="m-0 text-sm text-muted-foreground">{{ copy.authority }}</p>
        </div>
        <div class="grid min-w-0 gap-3 p-(--eg-space-5) md:p-(--eg-space-6) @5xl:hidden">
          @if (!fullMatrix()) {
            <dl class="m-0 grid min-w-0 gap-3" data-members-granted-summary>
              @for (row of grantedRows(); track row.membership.id) {
                <div class="grid min-w-0 gap-1">
                  <dt class="font-semibold wrap-anywhere">{{ row.membership.invited_email }}</dt>
                  <dd class="m-0 flex flex-wrap gap-2 wrap-anywhere">
                    @for (role of row.roles; track role.id) {
                      <span>{{ roleLabel(role) }}</span>
                    } @empty {
                      {{ copy.noRoles }}
                    }
                  </dd>
                </div>
              }
            </dl>
          }
          <button
            hlmBtn
            [variant]="'outline'"
            type="button"
            class="w-fit max-w-full whitespace-normal"
            [attr.aria-expanded]="fullMatrix()"
            [attr.aria-controls]="'members-full-matrix'"
            (click)="fullMatrix.set(!fullMatrix())"
          >
            {{ fullMatrix() ? grantedOnly : showFullMatrix }}
          </button>
        </div>
        <app-loading-pattern
          [layout]="'table'"
          [busy]="fetching()"
          [hasRows]="matrix().rows.length > 0"
        />
        <div
          hlmTableContainer
          #region
          class="table-scroll min-w-0 max-w-full rounded-b-xl @max-5xl:overflow-visible @5xl:overflow-x-auto @5xl:overscroll-x-contain @5xl:[contain:inline-size] focus-visible:outline-[length:var(--eg-focus-width)] focus-visible:outline-solid focus-visible:outline-ring focus-visible:outline-offset-[var(--eg-focus-offset)]"
          id="members-full-matrix"
          [class.@max-5xl:hidden]="!fullMatrix()"
          tabindex="0"
          role="region"
          [attr.aria-label]="copy.matrix"
        >
          <table
            [attr.aria-busy]="fetching()"
            hlmTable
            role="table"
            class="eg-table-layout caption-top border-collapse @max-5xl:block @max-5xl:min-w-0 @max-5xl:max-w-full [&_tbody]:@max-5xl:block [&_tr]:@max-5xl:block [&_thead]:@max-5xl:sr-only [&_th]:break-normal [&_td]:break-normal [&_tbody_th]:@max-5xl:grid [&_tbody_td]:@max-5xl:grid [&_tbody_th]:@max-5xl:gap-1 [&_tbody_td]:@max-5xl:gap-1 [&_tbody_th]:@max-5xl:whitespace-normal [&_tbody_td]:@max-5xl:whitespace-normal [&_tbody_th]:@max-5xl:wrap-anywhere [&_tbody_td]:@max-5xl:wrap-anywhere [&_tbody_th]:@max-5xl:min-h-[var(--eg-control-touch)] [&_tbody_td]:@max-5xl:min-h-[var(--eg-control-touch)] [&_tbody_tr]:@max-5xl:border-t"
            data-members-matrix
          >
            <caption hlmCaption class="sr-only">
              {{
                copy.matrix
              }}
            </caption>
            <thead hlmTHead role="rowgroup" class="bg-secondary">
              <tr hlmTr role="row">
                <th
                  hlmTh
                  [hlmTableColumn]="identityRole"
                  [columnKind]="emailKind"
                  [columnPriority]="primaryPriority"
                  role="columnheader"
                  scope="col"
                >
                  {{ copy.member }}
                </th>
                @for (role of matrix().columns; track role.id) {
                  <th
                    hlmTh
                    [hlmTableColumn]="statusRole"
                    [width]="roleHeaderWidth"
                    role="columnheader"
                    scope="col"
                    [id]="'matrix-role-' + role.id"
                    [textContent]="roleLabel(role)"
                  ></th>
                }
              </tr>
            </thead>
            <tbody hlmTBody role="rowgroup">
              @for (row of matrix().rows; track row.membership.id) {
                <tr hlmTr role="row">
                  <th
                    hlmTh
                    [hlmTableColumn]="identityRole"
                    [columnKind]="emailKind"
                    [columnPriority]="primaryPriority"
                    role="rowheader"
                    scope="row"
                    class="member-identity px-3 py-2 @max-5xl:w-full @max-5xl:min-w-0 @max-5xl:max-w-full"
                    [id]="'matrix-member-' + row.membership.id"
                  >
                    <span
                      class="record-label block text-xs font-medium text-muted-foreground whitespace-normal @5xl:hidden"
                      >{{ copy.member }}</span
                    >
                    <app-data-table-value
                      [value]="row.membership.invited_email"
                      [truncate]="true"
                    />
                  </th>
                  @for (role of matrix().columns; track role.id) {
                    <td
                      hlmTd
                      [hlmTableColumn]="statusRole"
                      [width]="roleValueWidth"
                      role="cell"
                      class="role-grant px-3 py-2 @max-5xl:w-full @max-5xl:min-w-0 @max-5xl:max-w-full"
                      [attr.headers]="
                        'matrix-member-' + row.membership.id + ' matrix-role-' + role.id
                      "
                    >
                      <span
                        class="record-label block text-xs font-medium text-muted-foreground whitespace-normal @5xl:hidden"
                        >{{ roleLabel(role) }}</span
                      >
                      <span
                        class="text-muted-foreground data-[granted=true]:font-semibold data-[granted=true]:text-foreground"
                        [attr.data-granted]="row.granted.has(role.id) ? 'true' : null"
                      >
                        {{ row.granted.has(role.id) ? copy.granted : copy.notGranted }}
                      </span>
                    </td>
                  }
                </tr>
              }
            </tbody>
          </table>
        </div>
      </section>
    } @else {
      <p hlmAlert role="status">{{ copy.rolesUnavailable }}</p>
    }
  `,
})
export class RoleMatrixComponent {
  private readonly injector = inject(Injector);
  readonly fetching = input(false);
  readonly matrix = input.required<{
    columns: readonly RoleView[];
    rows: readonly { membership: MembershipView; granted: ReadonlySet<string> }[];
  }>();
  readonly headingLevel = input<2 | 3>(3);
  protected readonly copy = MEMBERS_COPY;
  protected readonly roleLabel = memberRoleLabel;
  protected readonly subsectionHeadingSize = 'subsection' as const;
  protected readonly identityRole = 'identity' as const;
  protected readonly statusRole = 'status' as const;
  protected readonly emailKind = 'email' as const;
  protected readonly primaryPriority = 'primary' as const;
  protected readonly roleHeaderWidth = ROLE_HEADER_WIDTH;
  protected readonly roleValueWidth = ROLE_VALUE_WIDTH;
  protected readonly fullMatrix = signal(false);
  protected readonly grantedRows = computed(() =>
    this.matrix().rows.map((row) => ({
      membership: row.membership,
      roles: this.matrix().columns.filter((role) => row.granted.has(role.id)),
    })),
  );
  protected readonly showFullMatrix = $localize`:@@settings.members.show-full-matrix:Show all roles`;
  protected readonly grantedOnly = $localize`:@@settings.members.show-granted-only:Show granted roles only`;
  private readonly region = viewChild<ElementRef<HTMLElement>>('region');

  /** Shows every role and moves focus to the matrix, where the comparison starts. */
  reveal(): void {
    this.fullMatrix.set(true);
    afterNextRender(() => this.region()?.nativeElement.focus(), { injector: this.injector });
  }
}
