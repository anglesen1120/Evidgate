import { HttpRequest } from '@angular/common/http';
import type { FixtureEntry } from './fixture-catalog';
import { ManualRunsFixtureScenario } from './fixture-manual-run-scenario';
import { createManualRunState } from './fixture-manual-run-state';

const FOREIGN_ARTIFACT = '018f0000-0000-7000-8000-00000000ab01';

function download(
  scenario: ManualRunsFixtureScenario,
  artifactId: string,
  variant: string,
): FixtureEntry | undefined {
  const path = `/artifacts/${artifactId}/download-url`;
  return scenario.entry(new HttpRequest('GET', path), path, () => variant);
}

describe('ManualRunsFixtureScenario artifact downloads', () => {
  it.each(['ok', 'sensitivity-forbidden', 'state-conflict', 'error'])(
    'leaves an artifact it does not hold to other scenarios (variant %s)',
    (variant) => {
      expect(download(new ManualRunsFixtureScenario(), FOREIGN_ARTIFACT, variant)).toBeUndefined();
    },
  );

  it('answers for an artifact of its own state', () => {
    const [own] = createManualRunState().artifacts.keys();
    if (own === undefined) throw new Error('the seed holds no artifact');

    expect(
      download(new ManualRunsFixtureScenario(), own, 'sensitivity-forbidden')?.document.status,
    ).toBe(403);
  });
});
