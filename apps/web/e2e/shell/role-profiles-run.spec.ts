// The generation side of role profiles in a real browser over the fixtures build: who may choose a
// profile, exactly what the estimate and the run carry, what a finished run keeps, and every state
// the selector and the run note can show.
import { expect, test, type Page } from '@playwright/test';
import { seedStoredTheme, withVariants } from './support';
import {
  choose,
  CHECKLIST_ONLY,
  expectClean,
  expectCleanAtBothWidths,
  GENERATION,
  open,
  PAYMENTS,
  PROFILE_SELECT,
  PROFILES,
  reachEstimate,
  sent,
  tabTo,
  variant,
  WRITER,
} from './role-profiles.support';

const CHECKLIST_FLOW = [
  variant('createAuthoringGeneration', 'checklist-review'),
  variant('listChecklistItems', 'checklist-review'),
];
const PAYMENTS_V2 = 'Payments QA (fixture) · v2 · Custom profile';
const ESTIMATE = /\/authoring\/generations\/estimate$/;
const CREATE = /\/authoring\/generations$/;
const NOTE = '[data-generation-run-note]';

async function confirmRun(page: Page): Promise<void> {
  await page.locator('[data-generation-generate]').click();
  await page.locator('[data-preflight-confirm]').click();
  await expect(page.locator('[data-draft]')).toHaveCount(3);
}

/** Choosing drops the first estimate; this asks for the one that carries the choice. */
async function estimateAgain(page: Page): Promise<void> {
  await page.locator('[data-generation-reestimate]').click();
}

test('a reader without project:write chooses a profile and runs the generation', async ({
  page,
}) => {
  await open(page, GENERATION, CHECKLIST_FLOW);
  await reachEstimate(page);
  await choose(page, PROFILE_SELECT, PAYMENTS_V2);
  await page.locator(NOTE).fill('Focus on refunds.');
  await estimateAgain(page);
  await expect(page.locator('[data-estimate-profile]')).toContainText(PAYMENTS_V2);
  await expect(page.locator('[data-estimate-run-note]')).toBeVisible();
  await confirmRun(page);
});

test('the editor is read-only for a reader, with Save disabled and explained', async ({ page }) => {
  await open(page, `${PROFILES}/${PAYMENTS}`);
  const save = page.locator('[data-role-save]');
  await expect(save).toBeDisabled();
  await expect(save).toHaveAttribute('aria-describedby', /.+/);
  const reason = await save.getAttribute('aria-describedby');
  await expect(page.locator(`[id="${reason?.split(' ')[0]}"]`)).toContainText('project:write');
  await expect(page.locator('#role-instructions')).toHaveAttribute('readonly');
  await expect(page.locator('#role-name')).toHaveAttribute('readonly');
  await expect(page.locator('[data-role-retire]')).toHaveCount(0);
  await expectCleanAtBothWidths(page, 'read-only editor');
});

test('estimate and create send the ref and note shown; the run keeps them after a newer head', async ({
  page,
}) => {
  await open(page, GENERATION, [
    WRITER,
    variant('createAuthoringGeneration', 'profile-pinned'),
    variant('listChecklistItems', 'checklist-review'),
  ]);
  await reachEstimate(page);
  await choose(page, PROFILE_SELECT, PAYMENTS_V2);
  await page.locator(NOTE).fill('Focus on refunds.');
  await estimateAgain(page);
  await expect(page.locator('[data-estimate-profile]')).toContainText(PAYMENTS_V2);
  await confirmRun(page);

  const chosen = { profile_id: PAYMENTS, version_no: 2, source: 'custom' };
  const estimates = await sent(page, 'POST', ESTIMATE);
  expect(estimates.at(-1)?.body['role_profile_ref']).toEqual(chosen);
  expect(estimates.at(-1)?.body['run_note']).toBe('Focus on refunds.');
  const creates = await sent(page, 'POST', CREATE);
  expect(creates).toHaveLength(1);
  expect(creates[0]?.body['role_profile_ref']).toEqual(chosen);
  expect(creates[0]?.body['run_note']).toBe('Focus on refunds.');

  const pinned = page.locator('[data-provenance="profile"]');
  await expect(pinned).toContainText('Custom profile');
  await expect(pinned).toContainText(/Pinned version:\s*2/);

  // Somebody saves version 3; the run read again still names the version it used.
  await page.locator('[data-generation-settings]').click();
  await page.locator('[data-ai-role-profiles]').click();
  await page.locator(`[data-role-profile="${PAYMENTS}"]`).click();
  await page.locator('#role-instructions').fill('Cover refunds and chargebacks.');
  await page.locator('[data-role-save]').click();
  await expect(page.locator('[data-role-status]')).toContainText('3');
  await page.goBack();
  await page.goBack();
  await page.goBack();
  await expect(page).toHaveURL(/run=018f0000-0000-7000-8000-0000b7421021/);
  await expect(pinned).toContainText(/Pinned version:\s*2/);
  await expect(pinned).toContainText('Custom profile');
  await expectCleanAtBothWidths(page, 'pinned provenance');
});

test('a seed is sent with its seed version', async ({ page }) => {
  await open(page, GENERATION, CHECKLIST_FLOW);
  await reachEstimate(page);
  await choose(page, PROFILE_SELECT, /^QA checklist \(fixture\) · v1/);
  await estimateAgain(page);
  await expect(page.locator('[data-estimate-profile]')).toContainText('Platform seed');
  const ref = (await sent(page, 'POST', ESTIMATE)).at(-1)?.body['role_profile_ref'];
  expect(ref).toEqual({ profile_id: expect.any(String), version_no: 1, source: 'seed' });
});

const CATALOGUE_STATES = [
  {
    name: 'empty',
    operations: ['listRolePromptTemplates', 'listProjectRoleProfiles'],
    as: 'empty',
  },
  { name: 'error', operations: ['listProjectRoleProfiles'], as: 'unavailable' },
  { name: '403', operations: ['listProjectRoleProfiles'], as: 'forbidden' },
] as const;

for (const state of CATALOGUE_STATES) {
  test(`selector catalogue ${state.name} is shown at both widths`, async ({ page }) => {
    await open(
      page,
      GENERATION,
      state.operations.map((operation) => variant(operation, state.as)),
    );
    await reachEstimate(page);
    const card = page.locator('[data-generation-profile]');
    if (state.name === 'empty') {
      await expect(card.locator('[data-generation-profile-empty]')).toBeVisible();
    } else {
      await expect(
        card.getByRole('heading', {
          name: state.name === '403' ? 'Not authorized' : 'Service unavailable',
        }),
      ).toBeVisible();
    }
    await expectCleanAtBothWidths(page, `selector ${state.name}`);
  });
}

test('selector loading is announced, then the choices arrive', async ({ page }) => {
  await open(page, GENERATION, ['?fixture.latency=4000']);
  await reachEstimate(page);
  const card = page.locator('[data-generation-profile]');
  await expect(card).toContainText('Loading role profiles');
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(card).toContainText('Loading role profiles');
  await expectClean(page, 'selector loading 390');
  await page.setViewportSize({ width: 1440, height: 900 });
  await expectClean(page, 'selector loading 1440');
  await expect(card).not.toContainText('Loading role profiles', { timeout: 15_000 });
});

test('a session without authoring:read is told the platform default applies', async ({ page }) => {
  await open(page, GENERATION, [variant('listPermissions', 'role-profiles-generate-only')]);
  await reachEstimate(page);
  await expect(page.locator('[data-generation-profile-unreadable]')).toBeVisible();
  await expect(page.locator('[data-generation-profile-manage]')).toHaveCount(0);
  await expectCleanAtBothWidths(page, 'selector unreadable');
});

test('below the desktop width the choice is locked and said so', async ({ page }) => {
  await open(page, GENERATION);
  await reachEstimate(page);
  await choose(page, PROFILE_SELECT, PAYMENTS_V2);
  await page.setViewportSize({ width: 390, height: 844 });
  await expect(page.locator('[data-generation-profile-locked]')).toContainText('larger screen');
  await expect(page.locator(PROFILE_SELECT)).toBeDisabled();
  await expect(page.locator(NOTE)).toBeDisabled();
  await expectClean(page, 'selector locked 390');
});

test('a profile that moved past the chosen version says so and keeps the choice', async ({
  page,
}) => {
  await open(page, GENERATION, [variant('listProjectRoleProfiles', 'newer-head')]);
  await reachEstimate(page);
  await choose(page, PROFILE_SELECT, PAYMENTS_V2);
  await page.locator('[data-generation-back]').click();
  await page.locator('[data-generation-analyse]').click();
  await expect(page.locator('[data-generation-profile-newer]')).toContainText('Version 3');
  await expect(page.locator(PROFILE_SELECT)).toContainText('v2');
  await expectCleanAtBothWidths(page, 'selector newer head');
});

test('a profile that does not allow the output kind blocks the estimate', async ({ page }) => {
  await open(page, GENERATION, [variant('estimateAuthoringGeneration', 'cases-ready')]);
  await reachEstimate(page);
  await choose(page, PROFILE_SELECT, /Release checklist/);
  await page.locator('[data-stage-tab]').last().click();
  await page.locator('[data-item] [role=checkbox]').first().click();
  await page.locator('[data-request-estimate]').click();
  await expect(page.locator('[data-generation-profile-error]')).toContainText('output kind');
  await expect(page.locator('[data-generation-selection-blocked]')).toBeVisible();
  await expect(page.locator('[data-generation-reestimate]')).toBeDisabled();
  await expectCleanAtBothWidths(page, 'selector wrong kind');
  expect(await sent(page, 'POST', ESTIMATE)).not.toContainEqual(
    expect.objectContaining({
      body: expect.objectContaining({
        role_profile_ref: expect.objectContaining({ profile_id: CHECKLIST_ONLY }),
        action: 'test_cases',
      }),
    }),
  );

  await page.locator(PROFILE_SELECT).click();
  const retired = page.getByRole('option', { name: /Legacy accessibility/ });
  await expect(retired).toHaveAttribute('aria-disabled', 'true');
  await expect(retired).toContainText('retired');
  await expectClean(page, 'selector open with a retired profile');
  await page.keyboard.press('Escape');
});

const REFUSALS = [
  { as: 'profile-not-found', field: 'profile', says: 'no role profile was found' },
  { as: 'profile-retired', field: 'profile', says: 'retired' },
  { as: 'profile-kind', field: 'profile', says: 'output kind' },
  { as: 'profile-secret', field: 'profile', says: 'secret' },
  { as: 'note-too-long', field: 'note', says: '500' },
  { as: 'note-invalid-text', field: 'note', says: 'character' },
  { as: 'note-secret', field: 'note', says: 'secret' },
  { as: 'note-redaction', field: 'note', says: 'redact' },
] as const;

for (const refusal of REFUSALS) {
  test(`the server refusal ${refusal.as} is shown on its field and keeps the draft`, async ({
    page,
  }) => {
    await open(page, GENERATION, [variant('estimateAuthoringGeneration', refusal.as)]);
    await page.locator('textarea[name=requirement]').fill('Customers can pay an order by card.');
    await page.locator('app-generation-input-stage [role=combobox]').click();
    await page.getByRole('option').first().click();
    await page.locator('[data-generation-analyse]').click();
    // The first estimate is refused before a profile is chosen; choose one and ask again.
    await expect(page.locator('[data-generation-profile]')).toBeVisible();
    await choose(page, PROFILE_SELECT, PAYMENTS_V2);
    await page.locator(NOTE).fill('Use token fake-value-for-test.');
    await estimateAgain(page);
    const error = page.locator(
      refusal.field === 'note'
        ? '[data-generation-run-note-error]'
        : '[data-generation-profile-error]',
    );
    await expect(error).toContainText(new RegExp(refusal.says, 'i'));
    await expect(page.locator(NOTE)).toHaveValue('Use token fake-value-for-test.');
    await expect(page.locator(PROFILE_SELECT)).toContainText('v2');
    await expectCleanAtBothWidths(page, `refusal ${refusal.as}`);
  });
}

for (const locale of ['vi', 'en'] as const) {
  for (const theme of ['light', 'dark'] as const) {
    test(`${locale} ${theme}: the chosen profile and pinned run are axe clean`, async ({
      page,
    }) => {
      await seedStoredTheme(page, theme);
      await page.goto(
        withVariants(`/${locale}${GENERATION}`, [
          variant('createAuthoringGeneration', 'profile-pinned'),
          variant('listChecklistItems', 'checklist-review'),
        ]),
      );
      await reachEstimate(page);
      await choose(page, PROFILE_SELECT, /v2 ·/);
      await page.locator(NOTE).fill('Focus on refunds.');
      await estimateAgain(page);
      await expect(page.locator('[data-estimate-profile]')).toBeVisible();
      await expectCleanAtBothWidths(page, `${locale} ${theme} selector`);
      await confirmRun(page);
      await expect(page.locator('[data-provenance="profile"]')).toBeVisible();
      await expectCleanAtBothWidths(page, `${locale} ${theme} provenance`);
    });
  }
}

test('select, note and estimate work with the keyboard alone', async ({ page }) => {
  await open(page, GENERATION);
  await reachEstimate(page);
  await tabTo(page, PROFILE_SELECT);
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option').first()).toBeVisible();
  await page.keyboard.press('Home');
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option')).toHaveCount(0);
  await expect(page.locator(PROFILE_SELECT)).toBeFocused();
  await expect(page.locator(PROFILE_SELECT)).toContainText('v2');
  await tabTo(page, NOTE);
  await page.keyboard.type('Focus on refunds.');
  await tabTo(page, '[data-generation-reestimate]');
  await page.keyboard.press('Enter');
  await expect(page.locator('[data-estimate-run-note]')).toBeVisible();
  expect((await sent(page, 'POST', ESTIMATE)).at(-1)?.body).toMatchObject({
    run_note: 'Focus on refunds.',
  });
});
