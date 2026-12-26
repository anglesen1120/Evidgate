// The script file routes of the fixtures build: only known ids are answered, and the signed address
// it hands out reads back as the listed file.

import type { DownloadUrlResponse, GeneratedScriptArtifactList } from '@evidgate/sdk';

import { SCRIPT_IDS } from './fixture-generated-scripts-corpus';
import { fixturePresignedRead } from './fixture-generated-scripts-files';
import { GeneratedScriptsFixtureScenario } from './fixture-generated-scripts';
import { SCRIPTS, bodyOf, call, statusOf } from './fixture-generated-scripts.test-support';

describe('generated-script file fixtures', () => {
  const scenario = new GeneratedScriptsFixtureScenario();

  function files(scriptId: string, variant = 'ok'): GeneratedScriptArtifactList {
    return bodyOf(
      call(scenario, 'GET', `${SCRIPTS}/${scriptId}/artifacts`, {
        variant: { listGeneratedScriptArtifacts: variant },
      }),
    );
  }

  it('serves every listed openable file with the size it lists', async () => {
    const { items } = files(SCRIPT_IDS.ready);
    expect(items.length).toBeGreaterThan(0);
    for (const item of items) {
      const download = bodyOf<DownloadUrlResponse>(
        call(scenario, 'GET', `/artifacts/${item.artifact_id}/download-url`),
      );
      const read = await fixturePresignedRead({
        url: download.download_url,
        maxBytes: 1_000_000,
        signal: new AbortController().signal,
      });
      if (read.kind !== 'read') throw new Error(`${item.artifact_id} was ${read.kind}`);
      expect(read.bytes.length).toBe(item.bytes);
      if (item.kind === 'a11y_snapshot') {
        expect(JSON.parse(new TextDecoder().decode(read.bytes))).toMatchObject({
          schema_version: 1,
        });
      }
    }
  });

  it('leaves an artifact of another surface to the rest of the backend', () => {
    const other = '/artifacts/018f0000-0000-7000-8000-000000000999/download-url';
    expect(call(scenario, 'GET', other)).toBeUndefined();
  });

  it('answers the file list of known scripts only, empty or gated on request', () => {
    expect(files(SCRIPT_IDS.approved).items).toEqual([]);
    expect(files(SCRIPT_IDS.ready, 'empty').items).toEqual([]);
    expect(files(SCRIPT_IDS.ready, 'gated').items.every((item) => item.content_gated)).toBe(true);
    const unknown = `${SCRIPTS}/018f0000-0000-7000-8000-00000000ffff/artifacts`;
    expect(call(scenario, 'GET', unknown)).toBeUndefined();
    const refused = call(scenario, 'GET', `${SCRIPTS}/${SCRIPT_IDS.ready}/artifacts`, {
      variant: { listGeneratedScriptArtifacts: 'forbidden' },
    });
    expect(statusOf(refused)).toBe(403);
  });
});
