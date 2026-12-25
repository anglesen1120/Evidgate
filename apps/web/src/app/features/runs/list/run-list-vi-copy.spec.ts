import { readFileSync } from 'node:fs';

describe('run list Vietnamese copy', () => {
  it('names a parent run apart from an original run', () => {
    const catalog = new DOMParser().parseFromString(
      readFileSync('src/locale/messages.vi.xlf', 'utf8'),
      'application/xml',
    );
    const target = (id: string) =>
      catalog.querySelector(`trans-unit[id="${id}"] target`)?.textContent;
    expect(target('runs.list.parent-run')).toBeTruthy();
    expect(target('runs.list.parent-run')).not.toBe(target('runs.list.original'));
  });
});
