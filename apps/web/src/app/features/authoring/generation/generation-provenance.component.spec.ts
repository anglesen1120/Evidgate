import { TestBed } from '@angular/core/testing';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { GenerationFlowStore } from './generation-flow.store';
import { GenerationProvenanceComponent } from './generation-provenance.component';
import { detailWith } from './generation-stages.testing';

describe('GenerationProvenanceComponent role profile', () => {
  provideLayoutTestStubs();

  async function profileRow(ref: Record<string, unknown>): Promise<string> {
    TestBed.configureTestingModule({
      providers: [GenerationFlowStore, { provide: AuthoringGenerationDataService, useValue: {} }],
    });
    const fixture = TestBed.createComponent(GenerationProvenanceComponent);
    fixture.componentRef.setInput('detail', detailWith([], { role_profile_ref: ref }));
    await fixture.whenStable();
    const row = (fixture.nativeElement as HTMLElement).querySelector('[data-provenance="profile"]');
    return row?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  }

  it('names a custom pin with its pinned version and profile id', async () => {
    const text = await profileRow({
      source: 'custom',
      profile_id: 'profile-1',
      version_no: 4,
      content_hash: 'h',
    });
    expect(text).toContain('Source:Custom profile');
    expect(text).toContain('Pinned version:4');
    expect(text).toContain('Profile ID:profile-1');
  });

  it('names a seed pin with its pinned version', async () => {
    const text = await profileRow({
      source: 'seed',
      profile_id: 'tpl-1',
      version_no: 3,
      content_hash: 'h',
    });
    expect(text).toContain('Source:Platform seed');
    expect(text).toContain('Pinned version:3');
  });

  it.each([
    ['seed', 'Platform seed'],
    ['platform_default', 'Platform default prompt (no role profile)'],
    ['none', 'No role profile (translation)'],
    ['other_source', 'other_source'],
  ])('shows the %s source as "%s"', async (source, label) => {
    expect(await profileRow({ source, content_hash: 'h' })).toContain(`Source:${label}`);
  });
});
