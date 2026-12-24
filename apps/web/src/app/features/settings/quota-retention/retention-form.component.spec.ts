import { TestBed } from '@angular/core/testing';
import {
  acknowledge,
  consentBox,
  dialogButton,
  flush,
  mountRetention,
  refusal,
  STORED,
} from './retention-form.test-support';

function submit(root: HTMLElement): void {
  root
    .querySelector('form')
    ?.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

describe('RetentionFormComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('loads the selected project and displays both stored windows', async () => {
    const h = mountRetention();
    expect(h.root.textContent).toContain('Loading retention');
    await h.load();
    const form = await h.harness();
    expect(await (await form.artifact()).getProperty('value')).toBe('14');
    expect(await (await form.metadata()).getProperty('value')).toBe('90');
    expect(h.store.policy()).toEqual(STORED);
    h.http.verify();
  });

  it.each([
    ['', '90', 'retention-artifact'],
    ['', '', 'retention-artifact'],
    ['1.5', '90', 'retention-artifact'],
    ['14', '', 'retention-metadata'],
    ['30', '29', 'retention-metadata'],
  ])(
    'blocks invalid integer or ordered windows %s / %s with a focused linked summary for %s',
    async (artifact, metadata, field) => {
      const h = mountRetention();
      await h.load();
      await h.edit(artifact, metadata);
      submit(h.root);
      await h.settle();
      expect(h.root.querySelector('[aria-invalid="true"]')).not.toBeNull();
      const summary = h.root.querySelector<HTMLElement>('#retention-validation-error');
      expect(document.activeElement).toBe(summary);
      const link = summary?.querySelector<HTMLAnchorElement>(`a[href="#${field}"]`);
      expect(link).not.toBeNull();
      link?.click();
      expect(document.activeElement).toBe(h.root.querySelector(`#${field}`));
      expect(document.querySelector('[role="dialog"], [role="alertdialog"]')).toBeNull();
      h.http.expectNone((request) => request.method === 'PUT');
    },
  );

  it('does not impose deployment bounds and submits larger integer windows directly', async () => {
    const h = mountRetention();
    await h.load();
    await h.edit('150', '200');
    submit(h.root);
    const request = await h.take('PUT');
    expect(JSON.parse(String(request.request.body))).toEqual({
      artifact_days: 150,
      metadata_days: 200,
    });
    expect(document.querySelector('[role="dialog"], [role="alertdialog"]')).toBeNull();
    flush(request, { artifact_days: 150, metadata_days: 200 });
    await h.settle();
    expect(h.root.querySelector('[data-retention-saved]')).not.toBeNull();
    expect(h.store.policy()).toEqual({ artifact_days: 150, metadata_days: 200 });
  });

  it.each([
    ['7', '90', 'artifact_days'],
    ['14', '60', 'metadata_days'],
  ])(
    'warns before lowering %s / %s and requires explicit confirmation',
    async (artifact, metadata, field) => {
      const h = mountRetention();
      await h.load();
      await h.edit(artifact, metadata);
      submit(h.root);
      await h.settle();
      const dialog = document.querySelector('[role="alertdialog"]');
      expect(document.querySelector('[role="dialog"]')).toBeNull();
      await vi.waitFor(() =>
        expect(document.activeElement).toBe(dialogButton('[data-retention-cancel]')),
      );
      expect(dialog?.textContent).toContain('Shorten retention for ');
      expect(dialog?.querySelector(`[data-retention-impact="${field}"]`)).not.toBeNull();
      expect(dialog?.textContent).toContain('eligible for deletion');
      h.http.expectNone((request) => request.method === 'PUT');
      await acknowledge(h);
      dialogButton('[data-retention-confirm]').click();
      flush(await h.take('PUT'), {
        artifact_days: Number(artifact),
        metadata_days: Number(metadata),
      });
      await h.settle();
      expect(h.store.policy()).toEqual({
        artifact_days: Number(artifact),
        metadata_days: Number(metadata),
      });
    },
  );

  it('keeps the shortening dead until it is acknowledged, and asks again for the next warning', async () => {
    const h = mountRetention();
    await h.load();
    await h.edit('7', '90');
    submit(h.root);
    await h.settle();
    const confirm = () => dialogButton('[data-retention-confirm]');
    expect(document.querySelector('[role="alertdialog"] h2')?.textContent).toContain(
      'Shorten retention for First project?',
    );
    expect(confirm().disabled).toBe(true);
    const reason = () =>
      document.getElementById(confirm().getAttribute('aria-describedby') ?? '')?.textContent;
    expect(reason()).toContain('Tick the box above to save.');
    confirm().click();
    await h.settle();
    h.http.expectNone((request) => request.method === 'PUT');
    await acknowledge(h);
    expect(confirm().disabled).toBe(false);
    expect(confirm().hasAttribute('aria-describedby')).toBe(false);
    expect(document.getElementById('retention-consent-reason')).toBeNull();
    dialogButton('[data-retention-cancel]').click();
    await h.settle();
    submit(h.root);
    await h.settle();
    expect(consentBox().getAttribute('aria-checked')).toBe('false');
    expect(confirm().disabled).toBe(true);
  });

  it.each(['0', '-3'])('refuses a %s day window before any warning or write', async (days) => {
    const h = mountRetention();
    await h.load();
    await h.edit(days, '90');
    submit(h.root);
    await h.settle();
    expect(h.root.querySelector('#retention-artifact-error')?.textContent).toContain(
      'Enter at least 1 day.',
    );
    expect(document.querySelector('[role="alertdialog"]')).toBeNull();
    h.http.expectNone((request) => request.method === 'PUT');
  });

  it('cancel preserves the edited values and leaves server truth unchanged without a PUT', async () => {
    const h = mountRetention();
    await h.load();
    await h.edit('7', '60');
    submit(h.root);
    await h.settle();
    dialogButton('[data-retention-cancel]').click();
    await h.settle();
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(h.root.querySelector('[data-retention-save]')),
    );
    expect(h.store.policy()).toEqual(STORED);
    expect(await (await (await h.harness()).artifact()).getProperty('value')).toBe('7');
    expect(await (await (await h.harness()).metadata()).getProperty('value')).toBe('60');
    h.http.expectNone((request) => request.method === 'PUT');
  });

  it('Escape dismisses the alertdialog and restores Save focus without sending the lowering draft', async () => {
    const h = mountRetention();
    await h.load();
    await h.edit('7', '60');
    submit(h.root);
    await h.settle();
    const dialog = document.querySelector<HTMLElement>('[role="alertdialog"]');
    if (!dialog) throw new Error('Expected the deletion-impact alertdialog');
    dialog.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }),
    );
    await h.settle();
    await vi.waitFor(() => {
      expect(document.querySelector('[role="alertdialog"]')).toBeNull();
      expect(document.activeElement).toBe(h.root.querySelector('[data-retention-save]'));
    });
    expect(h.store.policy()).toEqual(STORED);
    expect(await (await (await h.harness()).artifact()).getProperty('value')).toBe('7');
    expect(await (await (await h.harness()).metadata()).getProperty('value')).toBe('60');
    h.http.expectNone((request) => request.method === 'PUT');
  });

  it('ignores Escape while the confirmed write is in flight', async () => {
    const h = mountRetention();
    await h.load();
    await h.edit('7', '90');
    submit(h.root);
    await h.settle();
    await acknowledge(h);
    dialogButton('[data-retention-confirm]').click();
    const put = await h.take('PUT');
    const content = document.querySelector<HTMLElement>('[data-slot="dialog-content"]');
    if (!content) throw new Error('Expected the deletion-impact dialog');
    const escape = new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true });
    content.dispatchEvent(escape);
    TestBed.tick();
    h.fixture.detectChanges();
    expect(escape.defaultPrevented).toBe(true);
    // The write owns the dialog: Escape must not even start its closing state.
    expect(content.getAttribute('data-state')).toBe('open');
    expect(content.isConnected).toBe(true);
    flush(put, { artifact_days: 7, metadata_days: 90 });
    await h.settle();
    expect(h.store.policy()).toEqual({ artifact_days: 7, metadata_days: 90 });
    h.http.verify();
  });

  it.each([422, 403, 404, 409])(
    'shows a %s refusal verbatim without replacing the stored windows',
    async (status) => {
      const h = mountRetention();
      await h.load();
      await h.edit('150', '200');
      submit(h.root);
      flush(await h.take('PUT'), refusal(status, 'The exact server refusal.'), status);
      await h.settle();
      expect(h.root.querySelector('[data-retention-error]')?.textContent).toContain(
        'The exact server refusal.',
      );
      expect(
        h.root.querySelector('[data-retention-error] [data-request-id]')?.textContent,
      ).toContain('request-retention');
      expect(h.store.policy()).toEqual(STORED);
      if (status === 422) {
        expect(h.root.querySelector('#retention-artifact-error')?.textContent).toContain('120');
        expect(h.root.querySelector('#retention-artifact')?.getAttribute('aria-invalid')).toBe(
          'true',
        );
        expect(document.activeElement).toBe(h.root.querySelector('#retention-validation-error'));
      }
    },
  );

  it('renders read-only values with a visible reason and no submit without write permission', async () => {
    const h = mountRetention(['project:read']);
    await h.load();
    expect(h.root.querySelector('#retention-read-only')?.textContent).toContain('Read only');
    expect(h.root.querySelector('[data-retention-current]')?.textContent).toContain('14');
    expect(h.root.querySelector('input')).toBeNull();
    expect(h.root.querySelector('[data-retention-save]')).toBeNull();
    expect(await h.store.save({ artifact_days: 30, metadata_days: 90 })).toBe(false);
    h.http.expectNone((request) => request.method === 'PUT');
  });

  it('does not read or show editable values without project read permission', async () => {
    const h = mountRetention(['project:write']);
    await h.settle();
    expect(h.root.querySelector('[data-retention-forbidden]')).not.toBeNull();
    expect(h.root.querySelector('form')).toBeNull();
    h.http.expectNone((request) => request.url.includes('/retention'));
  });

  it('shows a missing-project state without making an additional request', async () => {
    const h = mountRetention();
    await h.load();
    h.projects.set([]);
    await h.settle();
    expect(h.root.textContent).toContain('No project is available');
    expect(h.store.policy()).toBeNull();
  });
});
