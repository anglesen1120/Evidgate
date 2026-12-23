// The stateful half of the role profile fixtures: a create or save is read back by the screens
// that follow it. Any variant other than `ok` is left to the corpus.
import type { HttpRequest } from '@angular/common/http';
import type {
  CreateRoleProfileRequest,
  RoleProfile,
  RoleProfileDocument,
  RoleProfileSummary,
  RolePromptTemplate,
  SaveRoleProfileRequest,
} from '@evidgate/sdk';

import head from '../../../../../../fixtures/web-api/role-profile-head/input.json';
import versionOne from '../../../../../../fixtures/web-api/role-profile-version-1/input.json';
import retired from '../../../../../../fixtures/web-api/role-profile-retired/input.json';
import checklistOnly from '../../../../../../fixtures/web-api/role-profile-checklist-only/input.json';
import templates from '../../../../../../fixtures/web-api/authoring-generation-input-ready-templates/input.json';
import { findFixtureEntry } from './fixture-catalog';
import type { FixtureEntry } from './fixture-catalog-entries';
import permissions from '../../../../../../contracts/permissions.json';

const PATH = /^\/projects\/[^/]+\/role-profiles(?:\/([^/]+))?(\/versions)?$/;
const PROFILE_LIMIT = 20;

/** Sessions no corpus row holds: a writer who can also generate, and a generator without reads. */
const SESSIONS: Readonly<Record<string, readonly string[]>> = {
  'role-profiles-write': [
    'authoring:generate',
    'authoring:read',
    'authoring:write',
    'organization:read',
    'project:read',
    'project:write',
  ],
  'role-profiles-generate-only': ['authoring:generate', 'organization:read', 'project:read'],
};

export function roleProfilePermissions(variant: string): FixtureEntry | undefined {
  const codes = Object.hasOwn(SESSIONS, variant) ? SESSIONS[variant] : undefined;
  if (!codes) return undefined;
  return answer('listPermissions', {
    items: permissions.permissions.filter((entry) => codes.includes(entry.code)),
    next_cursor: null,
  });
}

/** The versions of one profile, newest first. */
type History = readonly [RoleProfile, ...RoleProfile[]];

function seeded(): Map<string, History> {
  const profiles: History[] = [
    [head.body as RoleProfile, versionOne.body as RoleProfile],
    [checklistOnly.body as RoleProfile],
    [retired.body as RoleProfile],
  ];
  return new Map(profiles.map((history) => [history[0].id, history]));
}

function summaryOf(history: History): RoleProfileSummary {
  const [current] = history;
  const { id, version_no, content_hash, retired: isRetired, seed, content } = current;
  return {
    id,
    version_no,
    content_hash,
    retired: isRetired,
    name: content.name,
    description: content.description,
    language: content.language,
    allowed_output_kinds: content.allowed_output_kinds,
    seed,
    created_at: (history.at(-1) ?? current).created_at,
    updated_at: current.created_at,
  };
}

function jsonBody<T>(request: HttpRequest<unknown>): T {
  return (typeof request.body === 'string' ? JSON.parse(request.body) : request.body) as T;
}

function receiptOf({ id, version_no, content_hash }: RoleProfile) {
  return { id, version_no, content_hash };
}

function answer(operation: string, body: unknown, status = 200, version?: number): FixtureEntry {
  return {
    name: 'role-profile-review-state',
    document: {
      operation_id: operation,
      variant: 'ok',
      status,
      headers: version === undefined ? {} : { ETag: `"${version}"` },
      latency_ms: 0,
      body,
    },
  };
}

export class RoleProfileFixtureScenario {
  private readonly profiles = seeded();
  private created = 0;
  private listReads = 0;

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    const match = PATH.exec(path);
    if (!match) return undefined;
    const [, id, versions] = match;
    if (id === undefined) {
      if (request.method === 'POST') {
        return variantFor('createProjectRoleProfile') === 'ok' ? this.create(request) : undefined;
      }
      return this.list(variantFor('listProjectRoleProfiles'));
    }
    if (request.method === 'PUT') {
      return this.save(request, id, variantFor('saveProjectRoleProfile'));
    }
    const operation = versions ? 'listProjectRoleProfileVersions' : 'getProjectRoleProfile';
    if (variantFor(operation) !== 'ok') return undefined;
    const history = this.profiles.get(id);
    if (!history) return findFixtureEntry('getProjectRoleProfile', 'not-found');
    return versions ? this.versions(history) : this.read(request, history);
  }

  /** `newer-head`: another editor saves the first profile between the first read and the next. */
  private list(variant: string): FixtureEntry | undefined {
    if (variant === 'newer-head') {
      this.listReads += 1;
      if (this.listReads === 2) this.saveElsewhere((head.body as RoleProfile).id);
    } else if (variant !== 'ok') {
      return undefined;
    }
    return answer('listProjectRoleProfiles', {
      items: [...this.profiles.values()].map(summaryOf),
      next_cursor: null,
    });
  }

  private saveElsewhere(id: string): void {
    const history = this.profiles.get(id);
    if (!history) return;
    const [current] = history;
    const content = {
      ...current.content,
      style_instructions: 'Another fixture editor saved these instructions.',
    };
    this.profiles.set(id, [
      { ...current, version_no: current.version_no + 1, content },
      ...history,
    ]);
  }

  private versions(history: History): FixtureEntry {
    return answer('listProjectRoleProfileVersions', {
      items: history.map((version) => ({
        version_no: version.version_no,
        content_hash: version.content_hash,
        retired: version.retired,
        author_membership_id: version.author_membership_id,
        created_at: version.created_at,
      })),
      next_cursor: null,
    });
  }

  private read(request: HttpRequest<unknown>, history: History): FixtureEntry | undefined {
    const asked = /[?&]version_no=(\d+)/.exec(request.urlWithParams)?.[1];
    const version =
      asked === undefined ? history[0] : history.find((row) => row.version_no === Number(asked));
    return version
      ? answer('getProjectRoleProfile', version, 200, version.version_no)
      : findFixtureEntry('getProjectRoleProfile', 'not-found');
  }

  private create(request: HttpRequest<unknown>): FixtureEntry | undefined {
    if (this.profiles.size >= PROFILE_LIMIT) {
      return findFixtureEntry('createProjectRoleProfile', 'quota');
    }
    const body = jsonBody<CreateRoleProfileRequest>(request);
    const seed = (templates.body.items as RolePromptTemplate[]).find(
      (template) => template.id === body.clone_seed?.id,
    );
    const content: RoleProfileDocument | undefined = body.content ?? seed?.profile_defaults;
    if (!content) return undefined;
    this.created += 1;
    const profile: RoleProfile = {
      ...(head.body as RoleProfile),
      id: `018f0000-0000-7000-8000-0000c13221${String(this.created).padStart(2, '0')}`,
      version_no: 1,
      content,
      retired: false,
      seed: seed
        ? {
            code: seed.seed_code,
            version: seed.seed_version,
            output_kind: seed.output_kind,
            locale: seed.locale,
          }
        : null,
      reason: body.reason ?? null,
    };
    this.profiles.set(profile.id, [profile]);
    return answer('createProjectRoleProfile', receiptOf(profile), 201);
  }

  private save(
    request: HttpRequest<unknown>,
    id: string,
    variant: string,
  ): FixtureEntry | undefined {
    const history = this.profiles.get(id);
    if (!history) return findFixtureEntry('getProjectRoleProfile', 'not-found');
    const [current] = history;
    if (variant === 'conflict') {
      // Another editor wins first, so the reload has something different to show.
      this.saveElsewhere(id);
      return findFixtureEntry('saveProjectRoleProfile', 'conflict');
    }
    if (variant !== 'ok') return undefined;
    if (request.headers.get('If-Match') !== `"${current.version_no}"`) {
      return findFixtureEntry('saveProjectRoleProfile', 'conflict');
    }
    const body = jsonBody<SaveRoleProfileRequest>(request);
    if (
      body.retired === current.retired &&
      JSON.stringify(body.content) === JSON.stringify(current.content)
    ) {
      return answer('saveProjectRoleProfile', receiptOf(current), 200);
    }
    const next: RoleProfile = {
      ...current,
      version_no: current.version_no + 1,
      content: body.content,
      retired: body.retired,
      reason: body.reason ?? null,
    };
    this.profiles.set(id, [next, ...history]);
    return answer('saveProjectRoleProfile', receiptOf(next), 201);
  }
}
