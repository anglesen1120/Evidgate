import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import {
  provideZonelessChangeDetection,
  signal,
  type Type,
  type WritableSignal,
} from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import {
  ActivatedRoute,
  convertToParamMap,
  provideRouter,
  Router,
  type ParamMap,
} from '@angular/router';
import type { ComponentHarness, ComponentHarnessConstructor } from '@angular/cdk/testing';
import type { RoleProfile, RoleProfileSummary, RolePromptTemplate } from '@evidgate/sdk';
import { BehaviorSubject } from 'rxjs';
import { vi, type Mock } from 'vitest';

import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import headDocument from '../../../../../../../fixtures/web-api/role-profile-head/input.json';
import versionOneDocument from '../../../../../../../fixtures/web-api/role-profile-version-1/input.json';
import listDocument from '../../../../../../../fixtures/web-api/role-profiles-list/input.json';
import templatesDocument from '../../../../../../../fixtures/web-api/authoring-generation-input-ready-templates/input.json';

export const HEAD = headDocument.body as RoleProfile;
export const VERSION_ONE = versionOneDocument.body as RoleProfile;
export const SUMMARIES = listDocument.body.items as RoleProfileSummary[];
export const SEEDS = templatesDocument.body.items as RolePromptTemplate[];
/** The templates a build offers before runs and releases open. */
export const OFFERED_SEEDS = SEEDS.filter(
  (seed) => seed.output_kind === 'checklist' || seed.output_kind === 'test_case',
);

export function refusal(
  kind: ApiError['kind'],
  overrides: Partial<ApiError> = {},
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status: 0,
    code: kind,
    message: kind,
    details: [],
    retryable: false,
    retryAfterSeconds: null,
    requestId: null,
    ...overrides,
  });
}

export interface RoleProfilesSetup {
  writable: WritableSignal<boolean>;
  narrow: WritableSignal<boolean>;
  /** The project the session publishes now; `null` while a scope guard resolves another. */
  project: WritableSignal<{ id: string } | null>;
  resolveScope: Mock;
  /** The route address; a new value stands for the router reusing the editor. */
  paramMap: BehaviorSubject<ParamMap>;
  data: { list: Mock; seeds: Mock; read: Mock; versions: Mock; create: Mock; save: Mock };
  navigate: Mock;
  mount: <C, H extends ComponentHarness>(
    component: Type<C>,
    harnessType: ComponentHarnessConstructor<H>,
  ) => Promise<{ fixture: ComponentFixture<C>; harness: H }>;
}

export function setupRoleProfiles(
  options: { profileId?: string; openEntries?: readonly string[] } = {},
): RoleProfilesSetup {
  const openEntries = options.openEntries ?? [];
  const writable = signal(true);
  const narrow = signal(false);
  const project = signal<{ id: string } | null>({ id: 'p1' });
  const resolveScope = vi.fn((_org: string, id: string) => {
    project.set({ id });
    return Promise.resolve('ok');
  });
  const paramMap = new BehaviorSubject(
    convertToParamMap({
      orgId: 'o1',
      projectId: 'p1',
      ...(options.profileId ? { profileId: options.profileId } : {}),
    }),
  );
  const receipt = { id: HEAD.id, version_no: 3, content_hash: HEAD.content_hash };
  const data = {
    list: vi.fn().mockResolvedValue({ items: SUMMARIES, next_cursor: null }),
    seeds: vi.fn().mockResolvedValue({ items: SEEDS, complete: true }),
    read: vi.fn((_project: string, _id: string, version?: number) =>
      Promise.resolve(version === 1 ? VERSION_ONE : HEAD),
    ),
    versions: vi.fn().mockResolvedValue({
      items: [HEAD, VERSION_ONE],
      next_cursor: null,
    }),
    create: vi.fn().mockResolvedValue({ ...receipt, id: 'created-profile', version_no: 1 }),
    save: vi.fn().mockResolvedValue({ receipt, appended: true }),
  };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
      { provide: ENTRY_ACTIVE, useValue: (id: string) => openEntries.includes(id) },
      { provide: ActivatedRoute, useValue: { paramMap } },
      { provide: RoleProfilesDataService, useValue: data },
      {
        provide: SessionStore,
        useValue: {
          currentOrg: signal({ id: 'o1' }),
          currentProject: project,
          resolveScope,
          has: (code: string) => code !== 'project:write' || writable(),
        },
      },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          narrow,
          canMutate: () => !narrow(),
          allowsMutation: () => !narrow(),
        },
      },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

  const mount: RoleProfilesSetup['mount'] = async (component, harnessType) => {
    const fixture = TestBed.createComponent(component);
    await fixture.whenStable();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, harnessType);
    return { fixture, harness };
  };

  return { writable, narrow, project, resolveScope, paramMap, data, navigate, mount };
}
