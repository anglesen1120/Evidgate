import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { TestBed } from '@angular/core/testing';
import type { AiSettingsView } from '@evidgate/sdk';
import { beforeEach, describe, expect, it } from 'vitest';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import headDocument from '../../../../../../../fixtures/web-api/ai-settings-head/input.json';
import templatesDocument from '../../../../../../../fixtures/web-api/ai-settings-templates/input.json';
import estimateDocument from '../../../../../../../fixtures/web-api/authoring-generation-opt-in-off-estimate/input.json';
import { GenerationFactsComponent } from '../generation/generation-facts.component';
import { GenerationFlowStore } from '../generation/generation-flow.store';
import { setupAiSettingsPage, type AiSettingsPageSetup } from './ai-settings.page.testing';

provideLayoutTestStubs();

class TemplateDialogHarness extends ComponentHarness {
  static hostSelector = '[role="dialog"]';
  readonly dirty = this.locatorForOptional('[data-ai-template-dirty]');
  readonly cancel = this.locatorFor('[data-ai-template-cancel]');
}

describe('AI settings states', () => {
  const head = headDocument.body as AiSettingsView;
  let setup: AiSettingsPageSetup;
  beforeEach(() => {
    setup = setupAiSettingsPage();
  });

  it('announces a missing first version only while none is saved', async () => {
    const first = await setup.mount();
    expect(await first.harness.count('[data-ai-empty]')).toBe(0);
    setup.data.read.mockResolvedValue({ view: { ...head, version_no: 0 }, etag: '"0"' });
    const second = await setup.mount();
    expect(await second.harness.count('[data-ai-empty]')).toBe(1);
  });

  it('warns before a template replaces unsaved edits, and not for an untouched draft', async () => {
    setup.data.templates.mockResolvedValue(templatesDocument.body);
    const { fixture, harness } = await setup.mount();
    const root = TestbedHarnessEnvironment.documentRootLoader(fixture);
    await harness.click('[data-ai-template]');
    const clean = await root.getHarness(TemplateDialogHarness);
    expect(await clean.dirty()).toBeNull();
    await (await clean.cancel()).click();
    await harness.fill('writing_style', 'My unsaved style');
    await harness.click('[data-ai-template]');
    const dirty = await root.getHarness(TemplateDialogHarness);
    expect(await dirty.dirty()).not.toBeNull();
  });

  it('gives the reason a reader cannot replace the draft from a template', async () => {
    setup.writable.set(false);
    setup.data.templates.mockResolvedValue(templatesDocument.body);
    const { harness } = await setup.mount();
    expect(await harness.attribute('[data-ai-template]', 'disabled')).not.toBeNull();
    expect(await harness.attribute('[data-ai-template]', 'aria-describedby')).toBe(
      'ai-template-reason',
    );
  });

  // The ai-settings contract carries no consent, so this screen may state none that could differ
  // from the answer generation shows for the same project.
  it('claims no consent state that could contradict the one generation shows', async () => {
    const estimate = estimateDocument.body;
    TestBed.configureTestingModule({
      providers: [
        {
          provide: GenerationFlowStore,
          useValue: {
            estimateForInput: () => estimate,
            cacheHit: () => estimate.cache_hit,
            costMicro: () => estimate.credit_cost_micro,
            profile: () => null,
            input: () => ({ runNote: '' }),
            locale: () => 'en',
          },
        },
      ],
    });
    const { harness } = await setup.mount();
    const facts = TestBed.createComponent(GenerationFactsComponent);
    await facts.whenStable();
    const generation = (facts.nativeElement as HTMLElement).textContent ?? '';
    expect(generation).toMatch(/Off\s*Organization AI opt-in\./);
    const consent = await (await harness.consent()).text();
    expect(consent).toBe('AI consent unavailable');
    const settings = await harness.text();
    expect(settings).not.toMatch(/\b(On|Off|Pending)\b\s*(Organization|·)/);
    expect(generation).toContain('manual');
    expect(settings).toContain('manual authoring remains available');
  });
});
