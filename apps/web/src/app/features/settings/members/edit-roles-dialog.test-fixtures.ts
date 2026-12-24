import { signal } from '@angular/core';
import type { MembershipView, RoleView } from '@evidgate/sdk';
import { vi } from 'vitest';
import type { ApiError } from '../../../core/http/api-error';
import type { MutationState, RoleChange } from './members.store';

export const admin: RoleView = {
  id: 'admin',
  code: 'tenant_admin',
  name: 'Organization administrator',
  is_builtin: true,
  created_at: '2026-10-25T00:00:00Z',
  version: 1,
};
export const viewer: RoleView = { ...admin, id: 'viewer', code: 'viewer', name: 'Viewer' };
export const auditor: RoleView = { ...admin, id: 'auditor', code: 'auditor', name: 'Auditor' };
export const membership: MembershipView = {
  id: 'member1',
  org_id: 'org1',
  invited_email: 'member@example.test',
  status: 'active',
  roles: [admin],
  created_at: '2026-10-25T00:00:00Z',
  updated_at: '2026-10-25T00:00:00Z',
  version: 1,
};
export const lastAdmin: ApiError = {
  kind: 'conflict',
  status: 409,
  code: 'last_admin',
  message: 'Server refusal: <strong>keep the final administrator</strong>.',
  requestId: 'request1',
  retryable: false,
  retryAfterSeconds: null,
  details: [],
};
type Applied = Pick<RoleChange, 'kind' | 'roleId'>;

export class FakeEditRolesStore {
  readonly roles = signal<readonly RoleView[]>([admin, viewer, auditor]);
  readonly members = signal<readonly MembershipView[]>([membership]);
  readonly editState = signal<MutationState>({ phase: 'idle', error: null });
  readonly editApplied = signal<readonly Applied[]>([]);
  readonly inviteState = signal<MutationState>({ phase: 'idle', error: null });
  readonly removeState = signal<MutationState>({ phase: 'idle', error: null });
  readonly memberById = (id: string) => this.members().find((value) => value.id === id);
  readonly changeRoles = vi.fn<(id: string, changes: readonly RoleChange[]) => Promise<boolean>>(
    () => Promise.resolve(true),
  );
  resetMutations(): void {
    this.editState.set({ phase: 'idle', error: null });
    this.editApplied.set([]);
  }
}
