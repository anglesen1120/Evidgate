import {
  RELEASE,
  digest,
  digestCopy,
  fullDigest,
  renderReleasePanel,
  setUpReleasePanel,
} from './release-panel.component.test-support';

describe('ReleasePanelComponent build labels', () => {
  setUpReleasePanel();

  const cellText = (row: Element | undefined, column: string) =>
    row?.querySelector(`app-data-table-cell[data-column-id="${column}"]`)?.textContent?.trim();

  it('adds no build label column when no component declares a label', async () => {
    const { root } = await renderReleasePanel();
    expect([...root.querySelectorAll('th')].map((header) => header.textContent?.trim())).toEqual([
      'Component',
      'Digest',
      'Environment revision',
    ]);
    expect(root.querySelector('[data-column-id="label"]')).toBeNull();
    expect(root.textContent).not.toContain('Not provided');
  });

  it('shows the label of a label-only component and offers nothing to copy', async () => {
    const { root } = await renderReleasePanel({
      release: {
        ...RELEASE,
        components: [
          { componentKey: 'web', label: 'build 42', digest: null, environmentRevisionId: null },
        ],
      },
    });
    const row = root.querySelector('tr[data-row-id="web"]')!;
    expect([...root.querySelectorAll('th')].map((header) => header.textContent?.trim())).toEqual([
      'Component',
      'Build label',
      'Digest',
      'Environment revision',
    ]);
    expect(cellText(row, 'label')).toBe('build 42');
    expect(cellText(row, 'digest')).toBe('Not provided');
    expect(cellText(row, 'environment')).toBe('Not provided');
    expect(row.querySelector('button')).toBeNull();
    expect(row.querySelector('app-copyable-identifier')).toBeNull();
  });

  it('shows label and digest together and marks only the absent members', async () => {
    const { root } = await renderReleasePanel({
      release: {
        ...RELEASE,
        components: [
          {
            componentKey: 'api',
            label: 'rc\u202e1',
            digest: digest('1'),
            environmentRevisionId: 'env-api-3',
          },
          { componentKey: 'web', label: null, digest: digest('2'), environmentRevisionId: null },
        ],
      },
    });
    const rows = [...root.querySelectorAll('tr[data-row-id]')];
    expect(rows.map((row) => cellText(row, 'label'))).toEqual(['rc⟨U+202E⟩1', 'Not provided']);
    expect(rows.map(fullDigest)).toEqual([
      `Digest for component api: ${digest('1')}`,
      `Digest for component web: ${digest('2')}`,
    ]);
    expect(digestCopy(rows[0]!)).not.toBeNull();
    expect(digestCopy(rows[1]!)).not.toBeNull();
    expect(
      rows[0]?.querySelector('[data-release-environment] app-copy-value-button'),
    ).not.toBeNull();
    expect(cellText(rows[1], 'environment')).toBe('Not provided');
  });
});
