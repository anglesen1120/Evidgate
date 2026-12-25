import { ReleaseListPage } from './release-list/release-list.page';
import { ReleaseViewPage } from './release-view/release-view.page';
import { routes } from './releases.routes';

describe('releases routes', () => {
  it('mounts the list at the empty path and one release at :releaseId, both heading level 1', async () => {
    expect(routes.map((route) => route.path)).toEqual(['', ':releaseId']);
    expect(routes.every((route) => route.data?.['pageHeadingLevel'] === 1)).toBe(true);
    const list = routes[0]?.loadComponent;
    const view = routes[1]?.loadComponent;
    if (list === undefined || view === undefined) throw new Error('missing lazy loader');
    expect(await list()).toBe(ReleaseListPage);
    expect(await view()).toBe(ReleaseViewPage);
  });
});
