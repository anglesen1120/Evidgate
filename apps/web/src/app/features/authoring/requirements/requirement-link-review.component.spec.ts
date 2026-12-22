import { ComponentHarness } from '@angular/cdk/testing';
import { TestBed } from '@angular/core/testing';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { REQUIREMENT_LINK_REVIEW_COPY as copy } from './requirement-link-review.copy';
import { coverageStore, data, mount, response } from './requirement-link.testing';
import { REQUIREMENT_LINKS_COPY as linksCopy } from './requirement-links.copy';
import { fakeRoute, headOf, versionRow } from './requirements.testing';

provideLayoutTestStubs();

class ReviewDialogHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-link-review-dialog';
  readonly reason = this.locatorForOptional('[data-dismiss-reason]');
  readonly confirm = this.locatorForOptional('[data-review-confirm]');
  readonly cancel = this.locatorFor('footer button[data-slot="dialog-close"]');
  readonly older = this.locatorFor('[data-load-older]');
  readonly reviewAgain = this.locatorForOptional('[data-review-again]');
  readonly changed = this.locatorForOptional('[data-review-changed]');
  readonly failure = this.locatorForOptional('[data-review-failure]');
  readonly reasonError = this.locatorForOptional('app-field-feedback p');
  readonly alreadyReviewed = this.locatorForOptional('[data-already-reviewed]');
  readonly alreadyCurrent = this.locatorForOptional('[data-already-current]');
  readonly pinned = this.locatorFor('[data-pinned-body]');
  readonly current = this.locatorFor('[data-current-body]');
  readonly versions = this.locatorFor('[data-review-versions]');

  async write(text: string): Promise<void> {
    await (await this.reason())!.setInputValue(text);
    await (await this.reason())!.dispatchEvent('input');
  }

  async submit(): Promise<void> {
    await (await this.confirm())!.click();
  }
}

function refusal(
  kind: ApiError['kind'],
  status: number,
  details: { path: string; reason: string }[] = [],
): ApiError {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Refused',
    details,
    retryable: false,
    requestId: null,
    retryAfterSeconds: null,
  }).error;
}

async function open(store: ReturnType<typeof coverageStore>, action: 'relink' | 'dismiss') {
  const { harness, loader } = await mount(store);
  const [trigger] =
    action === 'relink' ? await harness.relinkActions() : await harness.dismissActions();
  await trigger!.click();
  return { harness, loader, dialog: await loader.getHarness(ReviewDialogHarness) };
}

/** A refusal the fake store records the way the real one does. */
function refuse(store: ReturnType<typeof coverageStore>, error: ApiError) {
  return () => {
    store.staleFailure.set(error);
    return Promise.resolve(false);
  };
}

describe('requirement link review dialog', () => {
  beforeEach(() => {
    data.listRequirementVersions.mockReset().mockResolvedValue({
      items: [versionRow(2), versionRow(1, { body: 'Old text' })],
      next_cursor: null,
    });
    data.getRequirement.mockReset().mockResolvedValue(headOf({ body: 'New text' }));
  });

  afterEach(() => TestBed.resetTestingModule());

  it('relinks at the version whose text is on screen and returns focus to the row', async () => {
    const store = coverageStore(response);
    const { harness, loader, dialog } = await open(store, 'relink');

    expect(await (await dialog.pinned()).text()).toBe('Old text');
    expect(await (await dialog.current()).text()).toBe('New text');
    expect(await (await dialog.versions()).text()).toBe(copy.versions(1, 2));
    await dialog.submit();

    expect(store.relink).toHaveBeenCalledWith('l1', 'v1', 'v2');
    expect(await loader.getAllHarnesses(ReviewDialogHarness)).toHaveLength(0);
    expect(await (await harness.linkStatus()).text()).toBe(linksCopy.relinkDone);
    await vi.waitFor(() => expect(document.activeElement?.getAttribute('data-link')).toBe('l1'));
  });

  it('moves focus to the heading when the relinked row leaves the stale-only list', async () => {
    const store = coverageStore(response);
    store.setStaleOnly(true);
    const { dialog } = await open(store, 'relink');

    await dialog.submit();

    await vi.waitFor(() => expect(document.activeElement?.id).toBe('requirement-links-title'));
  });

  it('dismisses with a trimmed reason of exactly 500 characters', async () => {
    const store = coverageStore(response);
    const { harness, dialog } = await open(store, 'dismiss');
    const reason = '€'.repeat(500);

    await dialog.write(reason);
    await dialog.submit();

    expect(store.dismiss).toHaveBeenCalledWith('l1', 'v1', 'v2', reason);
    expect(await (await harness.linkStatus()).text()).toBe(linksCopy.dismissDone);
  });

  it('refuses an empty or over-long reason without a request', async () => {
    const store = coverageStore(response);
    const { dialog } = await open(store, 'dismiss');

    await dialog.write('   ');
    await dialog.submit();
    expect(await (await dialog.reasonError())!.text()).toContain(copy.reasonRequired);
    await dialog.write('a'.repeat(501));
    await dialog.submit();

    expect(await (await dialog.reasonError())!.text()).toContain(copy.reasonTooLong);
    expect(store.dismiss).not.toHaveBeenCalled();
  });

  it('puts the server refusal of a secret-shaped reason on the field', async () => {
    const store = coverageStore(response);
    store.dismiss.mockImplementation(
      refuse(
        store,
        refusal('validation', 422, [{ path: '/reason', reason: 'secret_value_detected' }]),
      ),
    );
    const { dialog } = await open(store, 'dismiss');

    await dialog.write('looks like a key');
    await dialog.submit();

    expect(await (await dialog.reasonError())!.text()).toContain(copy.reasonSecret);
    expect(await (await dialog.reason())!.getAttribute('aria-invalid')).toBe('true');
    await vi.waitFor(async () => expect(await (await dialog.reason())!.isFocused()).toBe(true));
    expect(await dialog.failure()).toBeNull();
  });

  it('asks for a fresh review after a 412 before it confirms again', async () => {
    const store = coverageStore(response);
    store.relink.mockImplementationOnce(refuse(store, refusal('precondition_failed', 412)));
    store.dismissStaleFailure.mockImplementation(() => store.staleFailure.set(null));
    const { dialog } = await open(store, 'relink');

    await dialog.submit();

    expect(await dialog.changed()).not.toBeNull();
    expect(await (await dialog.confirm())!.getProperty('disabled')).toBe(true);
    await vi.waitFor(async () =>
      expect(await (await dialog.reviewAgain())!.isFocused()).toBe(true),
    );
    await (await dialog.reviewAgain())!.click();

    expect(await dialog.changed()).toBeNull();
    expect(data.getRequirement).toHaveBeenCalledTimes(2);
    expect(await (await dialog.confirm())!.getProperty('disabled')).toBe(false);
  });

  it('says why a 403 saved nothing and keeps the dialog open', async () => {
    const store = coverageStore(response);
    store.dismiss.mockImplementation(refuse(store, refusal('forbidden', 403)));
    const { harness, dialog } = await open(store, 'dismiss');

    await dialog.write('Wording only.');
    await dialog.submit();

    expect(await (await dialog.failure())!.text()).toBe(copy.forbidden);
    expect(await (await harness.linkStatus()).text()).toBe('');
  });

  it('offers no confirm once a re-read shows the link current or reviewed', async () => {
    const store = coverageStore(response);
    const { dialog } = await open(store, 'dismiss');
    const [stale] = response.targets;

    store.view.set({
      ...response,
      targets: [
        {
          ...stale!,
          review: {
            reason: 'Done elsewhere.',
            reviewed_by_membership_id: null,
            reviewed_at: '2026-11-02T09:00:00Z',
          },
        },
      ],
    });
    expect(await dialog.alreadyReviewed()).not.toBeNull();
    expect(await dialog.confirm()).toBeNull();

    store.view.set({
      ...response,
      targets: [{ ...stale!, version_id: 'v2', stale: false, state: 'current', review: null }],
    });
    expect(await dialog.alreadyCurrent()).not.toBeNull();
    expect(await dialog.confirm()).toBeNull();
  });

  it('keeps the dialog open while the save is in flight', async () => {
    const store = coverageStore(response);
    // `Promise.withResolvers` is ES2024 and this project compiles against the ES2022 lib.
    let finish: (saved: boolean) => void = () => undefined;
    store.relink.mockImplementation(() => {
      store.linkBusy.set(true);
      return new Promise<boolean>((resolve) => (finish = resolve));
    });
    const { loader, dialog } = await open(store, 'relink');
    await dialog.submit();

    await (await dialog.cancel()).click();
    expect(await loader.getAllHarnesses(ReviewDialogHarness)).toHaveLength(1);

    store.linkBusy.set(false);
    finish(true);
    await vi.waitFor(async () =>
      expect(await loader.getAllHarnesses(ReviewDialogHarness)).toHaveLength(0),
    );
  });

  it('waits for the pinned text before it can confirm', async () => {
    data.listRequirementVersions
      .mockResolvedValueOnce({ items: [versionRow(2)], next_cursor: 'older' })
      .mockResolvedValue({ items: [versionRow(1, { body: 'Old text' })], next_cursor: null });
    const { dialog } = await open(coverageStore(response), 'relink');

    expect(await (await dialog.confirm())!.getProperty('disabled')).toBe(true);
    await (await dialog.older()).click();

    expect(await (await dialog.pinned()).text()).toBe('Old text');
    expect(await (await dialog.confirm())!.getProperty('disabled')).toBe(false);
  });

  it('cannot confirm while the current text cannot be read', async () => {
    data.getRequirement.mockRejectedValue(new Error('offline'));
    const { dialog } = await open(coverageStore(response, fakeRoute()), 'relink');

    expect(await (await dialog.confirm())!.getProperty('disabled')).toBe(true);
  });
});
