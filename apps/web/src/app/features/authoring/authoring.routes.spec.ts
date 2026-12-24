import type { Route, Routes } from '@angular/router';
import { PROJECT_SCOPE_ENTRY_ROUTES } from '../../app.routes';
import { AuthoringPage } from './authoring.page';
import { routes as areaRoutes } from './authoring.routes';
import { GenerationPage } from './generation/generation.page';
import { ImportExportPage } from './import-export/import-export.page';
import { ReportHistoryPage } from './reports/report-history.page';
import { RequirementsPage } from './requirements/requirements.page';
import { PendingChangesPage } from './pending-changes/pending-changes.page';

const TREE_ROUTE: Route = {
  path: '',
  pathMatch: 'full',
  component: AuthoringPage,
  data: { pageHeadingLevel: 1 },
};

/** The table's loaders take no arguments; the union also admits a params callback. */
function loadTable(route: Route | undefined): Promise<Routes> {
  const loader = route?.loadChildren;
  if (typeof loader !== 'function') {
    throw new Error(`No route table is mounted on /${route?.path ?? 'missing'}`);
  }
  return (loader as () => Promise<Routes>)();
}

function entryRoute(segment: string): Route | undefined {
  return PROJECT_SCOPE_ENTRY_ROUTES.find((route) => route.path === segment);
}

describe('authoring route tables', () => {
  it('mounts the tree page only on the authoring entry', async () => {
    const table = await loadTable(entryRoute('authoring'));
    expect(table.filter((route) => route.component === AuthoringPage)).toEqual([TREE_ROUTE]);
    expect(table.map((route) => route.path)).toEqual([
      '',
      'import-export',
      'requirements',
      'reports',
      'reports/new',
      'reports/:reportId',
      'manual-runs',
      'manual-runs/new',
      'manual-runs/:manualRunId',
    ]);
    const history = table[3];
    if (typeof history?.loadComponent !== 'function')
      throw new Error('the reports child route has no component loader');
    expect(await history.loadComponent()).toBe(ReportHistoryPage);
    const importExport = table[1];
    if (importExport === undefined) throw new Error('authoring has no import-export child route');
    if (typeof importExport.loadComponent !== 'function')
      throw new Error('the import-export child route has no component loader');
    expect(importExport.data).toEqual({ pageHeadingLevel: 1 });
    expect(await importExport.loadComponent()).toBe(ImportExportPage);
    const requirements = table[2];
    if (requirements === undefined) throw new Error('authoring has no requirements child route');
    if (typeof requirements.loadComponent !== 'function')
      throw new Error('the requirements child route has no component loader');
    expect(requirements.data).toEqual({ pageHeadingLevel: 1 });
    expect(await requirements.loadComponent()).toBe(RequirementsPage);
    expect(requirements.children?.map((route) => route.path)).toEqual([
      '',
      'new',
      ':requirementId',
    ]);
  });

  it('mounts the generation screen on the generation entry', async () => {
    const table = await loadTable(entryRoute('generation'));
    expect(table).toEqual(areaRoutes);
    const screen = table[0];
    if (screen === undefined || typeof screen.loadComponent !== 'function')
      throw new Error('generation has no component loader');
    expect(screen.data).toEqual({ pageHeadingLevel: 1 });
    expect((await screen.loadComponent()) as unknown).toBe(GenerationPage);
  });

  it('mounts the pending-changes screen on its own entry route', async () => {
    const table = await loadTable(entryRoute('pending-changes'));
    expect(table.map((route) => route.path)).toEqual(['']);
    const screen = table[0];
    if (screen === undefined || typeof screen.loadComponent !== 'function')
      throw new Error('pending-changes has no component loader');
    expect(screen.data).toEqual({ pageHeadingLevel: 1 });
    expect((await screen.loadComponent()) as unknown).toBe(PendingChangesPage);
  });
});
