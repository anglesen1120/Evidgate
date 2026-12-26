// The feature tree once a review changes it: create, rename, delete and reorder, held in memory for
// the page session. Reads stay on the corpus until the first write, except in the `empty` variant.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { AuthoringTreeResponse, NodeDto } from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog-entries';
import { commonRefusal, refuse } from './fixture-manual-run-answers';
import { answer } from './fixture-requirement-seed';
import { objectBody } from './fixture-requirements';

const ROUTE = /^\/projects\/[^/]+\/authoring\/nodes(?:\/([^/]+?))?(\/reorder)?$/;
/** A node's kind is its depth: only a module is a root and a sub-category is a leaf. */
const LEVELS = ['module', 'feature', 'category', 'sub_category'] as const;

type VariantFor = (operation: string) => string;

function etag(version: number): string {
  return '"' + version + '"';
}

export class AuthoringTreeFixtureNodes {
  private nodes: Map<string, NodeDto> | null = null;

  constructor(private readonly seed: () => readonly NodeDto[]) {}

  titleOf(id: string): string | undefined {
    const node = this.nodes?.get(id) ?? this.seed().find((row) => row.node_id === id);
    return node?.title;
  }

  /** Once a write (or an empty-project read) happened, reads answer from memory. */
  get held(): boolean {
    return this.nodes !== null;
  }

  read(variant: string, id: string | null): FixtureEntry | undefined {
    const nodes = this.store(variant);
    const node = id === null ? null : nodes.get(id);
    if (node === undefined) return undefined;
    const body: AuthoringTreeResponse = {
      items: this.children(nodes, node?.node_id ?? null),
      next_cursor: null,
      ...(node === null ? {} : { node, path: this.path(nodes, node) }),
    };
    return answer('listAuthoringTree', body);
  }

  write(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const match = ROUTE.exec(path);
    if (!match) return undefined;
    const [, id, reorder] = match;
    const operation =
      id === undefined
        ? 'createAuthoringNode'
        : reorder !== undefined
          ? 'reorderAuthoringNodes'
          : request.method === 'DELETE'
            ? 'deleteAuthoringNode'
            : 'updateAuthoringNode';
    const variant = variantFor(operation);
    if (variant !== 'ok') return commonRefusal(request, operation, variant);
    const nodes = this.store(variantFor('listAuthoringTree'));
    if (id === undefined) {
      return request.method === 'POST' ? this.create(request, nodes) : undefined;
    }
    const node = nodes.get(id);
    if (node === undefined) return undefined;
    if (reorder !== undefined) return this.reorder(request, nodes, node);
    if (request.headers.get('If-Match') !== etag(node.version)) {
      return refuse(request, operation, 412, 'precondition_failed', [
        { path: '/If-Match', reason: 'stale' },
      ]);
    }
    if (request.method === 'PATCH') return this.rename(request, nodes, node);
    return request.method === 'DELETE' ? this.remove(request, nodes, node) : undefined;
  }

  private create(request: HttpRequest<unknown>, nodes: Map<string, NodeDto>): FixtureEntry {
    const body = objectBody(request);
    const title = typeof body['title'] === 'string' ? body['title'].trim() : '';
    const parentId = typeof body['parent_id'] === 'string' ? body['parent_id'] : null;
    const refused = (path: string, reason: string) =>
      refuse(request, 'createAuthoringNode', 422, 'authoring_parent_invalid', [{ path, reason }]);
    if (title === '' || title.length > 200) return refused('/title', 'invalid');
    const parent = parentId === null ? null : nodes.get(parentId);
    if (parent === undefined) return refused('/parent_id', 'parent_not_found');
    const kind = LEVELS[parent === null ? 0 : LEVELS.indexOf(parent.kind) + 1];
    if (kind === undefined || kind !== body['kind']) {
      return refused('/parent_id', 'parent_kind_invalid');
    }
    const siblings = this.children(nodes, parentId);
    const node: NodeDto = {
      node_id: newUuid(),
      parent_id: parentId,
      kind,
      title,
      position: (siblings.at(-1)?.position ?? -1) + 1,
      version: 1,
      child_count: 0,
      item_count: 0,
    };
    nodes.set(node.node_id, node);
    if (parent !== null) {
      nodes.set(parent.node_id, { ...parent, child_count: parent.child_count + 1 });
    }
    return answer(
      'createAuthoringNode',
      { node_id: node.node_id, version: node.version },
      { status: 201, etag: etag(node.version) },
    );
  }

  private rename(
    request: HttpRequest<unknown>,
    nodes: Map<string, NodeDto>,
    node: NodeDto,
  ): FixtureEntry {
    const value = objectBody(request)['title'];
    const title = typeof value === 'string' ? value.trim() : node.title;
    if (title === '' || title.length > 200) {
      return refuse(request, 'updateAuthoringNode', 422, 'request_invalid', [
        { path: '/title', reason: 'invalid' },
      ]);
    }
    const changed = title !== node.title;
    const version = node.version + (changed ? 1 : 0);
    nodes.set(node.node_id, { ...node, title, version });
    return answer('updateAuthoringNode', { version, changed }, { etag: etag(version) });
  }

  private remove(
    request: HttpRequest<unknown>,
    nodes: Map<string, NodeDto>,
    node: NodeDto,
  ): FixtureEntry {
    const held =
      node.child_count > 0 ? 'node_has_children' : node.item_count > 0 ? 'node_has_items' : null;
    if (held !== null) {
      return refuse(request, 'deleteAuthoringNode', 409, 'authoring_not_empty', [
        { path: '/node_id', reason: held },
      ]);
    }
    nodes.delete(node.node_id);
    const parent = node.parent_id === null ? undefined : nodes.get(node.parent_id);
    if (parent !== undefined) {
      nodes.set(parent.node_id, { ...parent, child_count: parent.child_count - 1 });
    }
    return answer('deleteAuthoringNode', undefined, { status: 204 });
  }

  /** The order tag is not recomputed here: an incomplete set is what the review can produce. */
  private reorder(
    request: HttpRequest<unknown>,
    nodes: Map<string, NodeDto>,
    node: NodeDto,
  ): FixtureEntry {
    const siblings = this.children(nodes, node.parent_id);
    const value = objectBody(request)['ordered_ids'];
    const ordered: unknown[] = Array.isArray(value) ? value : [];
    const complete =
      ordered.length === siblings.length &&
      siblings.every((sibling) => ordered.includes(sibling.node_id));
    if (!complete) {
      return refuse(request, 'reorderAuthoringNodes', 422, 'request_invalid', [
        { path: '/ordered_ids', reason: 'incomplete' },
      ]);
    }
    let changed = false;
    for (const sibling of siblings) {
      const position = ordered.indexOf(sibling.node_id);
      if (position === sibling.position) continue;
      changed = true;
      nodes.set(sibling.node_id, { ...sibling, position, version: sibling.version + 1 });
    }
    return answer('reorderAuthoringNodes', { changed });
  }

  private children(nodes: Map<string, NodeDto>, parentId: string | null): NodeDto[] {
    return [...nodes.values()]
      .filter((node) => node.parent_id === parentId)
      .sort((a, b) => a.position - b.position);
  }

  private path(
    nodes: Map<string, NodeDto>,
    node: NodeDto,
  ): NonNullable<AuthoringTreeResponse['path']> {
    const parent = node.parent_id === null ? undefined : nodes.get(node.parent_id);
    if (parent === undefined) return [];
    const { node_id, kind, title } = parent;
    return [...this.path(nodes, parent), { node_id, kind, title }];
  }

  private store(variant: string): Map<string, NodeDto> {
    this.nodes ??= new Map(
      (variant === 'empty' ? [] : this.seed()).map((node) => [node.node_id, node] as const),
    );
    return this.nodes;
  }
}
