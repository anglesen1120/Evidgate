import { HttpRequest } from '@angular/common/http';
import type { RoleProfile, RoleProfileListResponse } from '@evidgate/sdk';

import templates from '../../../../../../fixtures/web-api/authoring-generation-input-ready-templates/input.json';
import head from '../../../../../../fixtures/web-api/role-profile-head/input.json';
import { FIXTURE_CATALOG_ROLE_PROFILE_ROWS } from './fixture-catalog-role-profile-rows';
import { VALIDATOR } from './fixture-contract.support';
import { RoleProfileFixtureScenario } from './fixture-role-profile';
import { FIXTURE_ROUTES } from './fixture-routes';

const PROFILES = '/projects/p/role-profiles';

function send(
  scenario: RoleProfileFixtureScenario,
  method: 'GET' | 'POST' | 'PUT',
  path: string,
  options: { body?: unknown; ifMatch?: string; variant?: string } = {},
) {
  let request =
    method === 'GET'
      ? new HttpRequest(method, path)
      : new HttpRequest(method, path, options.body ?? {});
  if (options.ifMatch) request = request.clone({ setHeaders: { 'If-Match': options.ifMatch } });
  const document = scenario.entry(
    request,
    path.split('?')[0] ?? path,
    () => options.variant ?? 'ok',
  )?.document;
  expect(document, `${method} ${path}`).toBeDefined();
  if (!document) throw new Error('unanswered');
  expect(
    VALIDATOR.validateResponse(document.operation_id, document.status, document.body).errors,
    `${method} ${path}`,
  ).toEqual([]);
  return document;
}

const listed = (scenario: RoleProfileFixtureScenario) =>
  (send(scenario, 'GET', PROFILES).body as RoleProfileListResponse).items;

describe('role profile response contracts', () => {
  it('validates every corpus answer and refusal against OpenAPI', () => {
    expect(FIXTURE_CATALOG_ROLE_PROFILE_ROWS.length).toBe(17);
    for (const { name, document } of FIXTURE_CATALOG_ROLE_PROFILE_ROWS) {
      expect(
        VALIDATOR.validateResponse(document.operation_id, document.status, document.body).errors,
        name,
      ).toEqual([]);
      expect(FIXTURE_ROUTES.some((route) => route.operationId === document.operation_id)).toBe(
        true,
      );
    }
  });

  it('starts with a two-kind profile, a checklist-only one and a retired one', () => {
    const scenario = new RoleProfileFixtureScenario();
    expect(
      listed(scenario).map((row) => [row.version_no, row.retired, row.allowed_output_kinds]),
    ).toEqual([
      [2, false, ['checklist', 'test_case']],
      [1, false, ['checklist']],
      [3, true, ['test_case']],
    ]);
  });

  it('reads a save back as the next version and keeps the earlier one', () => {
    const scenario = new RoleProfileFixtureScenario();
    const path = `${PROFILES}/${head.body.id}`;
    const content = { ...head.body.content, style_instructions: 'New instructions.' };

    const saved = send(scenario, 'PUT', path, {
      body: { content, retired: false },
      ifMatch: '"2"',
    });

    expect(saved.status).toBe(201);
    expect((send(scenario, 'GET', path).body as RoleProfile).content).toEqual(content);
    expect(
      (send(scenario, 'GET', `${path}?version_no=2`).body as RoleProfile).content
        .style_instructions,
    ).toBe(head.body.content.style_instructions);
    send(scenario, 'GET', `${path}/versions`);
  });

  it('answers 200 for unchanged content and 412 for an outdated version', () => {
    const scenario = new RoleProfileFixtureScenario();
    const path = `${PROFILES}/${head.body.id}`;
    const body = { content: head.body.content, retired: false };

    expect(send(scenario, 'PUT', path, { body, ifMatch: '"2"' }).status).toBe(200);
    expect(send(scenario, 'PUT', path, { body, ifMatch: '"1"' }).status).toBe(412);
  });

  it('moves the head on the conflict variant so a reload differs from the draft', () => {
    const scenario = new RoleProfileFixtureScenario();
    const path = `${PROFILES}/${head.body.id}`;

    const refused = send(scenario, 'PUT', path, {
      body: { content: head.body.content, retired: false },
      ifMatch: '"2"',
      variant: 'conflict',
    });

    expect(refused.status).toBe(412);
    expect((send(scenario, 'GET', path).body as RoleProfile).version_no).toBe(3);
  });

  it('clones a seed into a new profile and refuses the one past the limit', () => {
    const scenario = new RoleProfileFixtureScenario();
    const seed = templates.body.items[0];
    const body = { clone_seed: { id: seed?.id, seed_version: seed?.seed_version } };

    for (let count = listed(scenario).length; count < 20; count += 1) {
      expect(send(scenario, 'POST', PROFILES, { body }).status).toBe(201);
    }

    expect(send(scenario, 'POST', PROFILES, { body }).status).toBe(422);
    expect(listed(scenario)).toHaveLength(20);
  });

  it('leaves every other variant to the corpus', () => {
    const scenario = new RoleProfileFixtureScenario();
    expect(
      scenario.entry(new HttpRequest('GET', PROFILES), PROFILES, () => 'empty'),
    ).toBeUndefined();
  });
});
