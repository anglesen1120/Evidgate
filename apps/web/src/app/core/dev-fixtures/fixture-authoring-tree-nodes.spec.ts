import { HttpRequest } from '@angular/common/http';
import type { AuthoringTreeResponse, CreateNodeResponse } from '@evidgate/sdk';

import { AuthoringTreeFixtureScenario } from './fixture-authoring-tree';
import { VALIDATOR } from './fixture-contract.support';

const base = '/projects/018f0000-0000-7000-8000-000000000011/authoring';

function setup(variant: 'ok' | 'empty') {
  const scenario = new AuthoringTreeFixtureScenario();
  const variants = (operation: string) => (operation === 'listAuthoringTree' ? variant : 'ok');
  const read = (query = '') => {
    const entry = scenario.entry(new HttpRequest('GET', `${base}/tree${query}`), variant);
    const document = entry!.document;
    expect(
      VALIDATOR.validateResponse('listAuthoringTree', document.status, document.body).errors,
    ).toEqual([]);
    return document.body as AuthoringTreeResponse;
  };
  const write = (
    operation: string,
    method: string,
    path: string,
    body: unknown,
    version?: number,
  ) => {
    const request = new HttpRequest<unknown>(method, `${base}${path}`, body).clone(
      version === undefined ? {} : { setHeaders: { 'If-Match': `"${version}"` } },
    );
    const entry = scenario.nodes.write(request, `${base}${path}`, variants);
    if (!entry) return undefined;
    const { status, body: answered } = entry.document;
    expect(VALIDATOR.validateResponse(operation, status, answered).errors).toEqual([]);
    return { status, body: answered };
  };
  const create = (kind: string, title: string, parentId?: string) =>
    write('createAuthoringNode', 'POST', '/nodes', {
      kind,
      title,
      ...(parentId ? { parent_id: parentId } : {}),
    });
  return { read, write, create };
}

describe('authoring tree write fixtures', () => {
  it('builds a tree from an empty project and reads each level back', () => {
    const { read, create } = setup('empty');
    expect(read().items).toEqual([]);

    const module = (create('module', 'Accounts')!.body as CreateNodeResponse).node_id;
    const feature = (create('feature', 'Sign in', module)!.body as CreateNodeResponse).node_id;

    expect(read().items).toMatchObject([{ node_id: module, child_count: 1 }]);
    const page = read(`?node_id=${feature}`);
    expect(page.node?.title).toBe('Sign in');
    expect(page.path).toMatchObject([{ node_id: module, title: 'Accounts' }]);
  });

  it('refuses a stale version, a node that holds content and a wrong kind', () => {
    const { read, write, create } = setup('ok');
    const root = read().items[0]!;

    expect(
      write('updateAuthoringNode', 'PATCH', `/nodes/${root.node_id}`, { title: 'New' }, 99),
    ).toMatchObject({ status: 412 });
    expect(
      write('deleteAuthoringNode', 'DELETE', `/nodes/${root.node_id}`, null, root.version),
    ).toMatchObject({ status: 409 });
    expect(create('category', 'Too deep', root.node_id)).toMatchObject({ status: 422 });
  });

  it('renames, reorders and deletes, and knows no other node', () => {
    const { read, write, create } = setup('empty');
    const first = (create('module', 'One')!.body as CreateNodeResponse).node_id;
    const second = (create('module', 'Two')!.body as CreateNodeResponse).node_id;

    write('updateAuthoringNode', 'PATCH', `/nodes/${first}`, { title: 'Renamed' }, 1);
    write('reorderAuthoringNodes', 'POST', `/nodes/${second}/reorder`, {
      ordered_ids: [second, first],
    });
    expect(read().items.map((node) => node.title)).toEqual(['Two', 'Renamed']);

    write('deleteAuthoringNode', 'DELETE', `/nodes/${second}`, null, 2);
    expect(read().items).toMatchObject([{ node_id: first }]);
    expect(write('deleteAuthoringNode', 'DELETE', `/nodes/${second}`, null, 2)).toBeUndefined();
  });
});
