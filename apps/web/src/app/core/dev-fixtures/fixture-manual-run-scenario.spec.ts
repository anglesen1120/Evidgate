import { HttpRequest } from '@angular/common/http';
import type { FixtureEntry } from './fixture-catalog';
import { manualRunPermissions, ManualRunsFixtureScenario } from './fixture-manual-run-scenario';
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

describe('manual run review sessions', () => {
  it('give the author every default grant plus the right to run tests', () => {
    const codes = (variant: string) => {
      const body = manualRunPermissions(variant)?.document.body as { items: { code: string }[] };
      return body.items.map((row) => row.code);
    };

    expect(codes('manual-run-author')).toEqual(
      expect.arrayContaining([...codes('manual-run-write'), 'authoring:generate']),
    );
    expect(codes('manual-run-write')).not.toContain('authoring:generate');
  });
});
