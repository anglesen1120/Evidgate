import type { NodeDto } from '@evidgate/sdk';

import type { ApiError } from '../../core/http/api-error';

export type NodeKind = NodeDto['kind'];

/** The kind a node takes when it is added under each kind; a sub-category is a leaf. */
export const CHILD_KIND: Readonly<Record<NodeKind, NodeKind | null>> = {
  module: 'feature',
  feature: 'category',
  category: 'sub_category',
  sub_category: null,
};

export const TREE_WRITE_COPY = {
  add: {
    module: $localize`:@@authoring.tree.write.add-module:Add module`,
    feature: $localize`:@@authoring.tree.write.add-feature:Add feature`,
    category: $localize`:@@authoring.tree.write.add-category:Add category`,
    sub_category: $localize`:@@authoring.tree.write.add-sub-category:Add sub-category`,
  },
  actions: (title: string) =>
    $localize`:@@authoring.tree.write.actions:Actions for ${title}:title:`,
  rename: $localize`:@@authoring.tree.write.rename:Rename`,
  moveUp: $localize`:@@authoring.tree.write.move-up:Move up`,
  moveDown: $localize`:@@authoring.tree.write.move-down:Move down`,
  delete: $localize`:@@authoring.tree.write.delete:Delete`,
  firstFeature: $localize`:@@authoring.tree.write.first-feature:Create the first feature`,
  firstDescription: $localize`:@@authoring.tree.write.first-description:A feature belongs to a module. Name both.`,
  emptyWriter: $localize`:@@authoring.tree.write.empty-writer:Create a module and its first feature, then add requirements and test cases. To bring in a checklist, use Import and export.`,
  emptyReader: $localize`:@@authoring.tree.write.empty-reader:Someone with permission to edit this project can create the first feature.`,
  under: (title: string) => $localize`:@@authoring.tree.write.under:Under ${title}:title:`,
  renameTitle: (title: string) =>
    $localize`:@@authoring.tree.write.rename-title:Rename ${title}:title:`,
  deleteTitle: (title: string) =>
    $localize`:@@authoring.tree.write.delete-title:Delete ${title}:title:?`,
  deleteBody: $localize`:@@authoring.tree.write.delete-body:It is removed from the feature tree. A node with child nodes or checklist items cannot be deleted.`,
  name: $localize`:@@authoring.tree.write.name:Name`,
  moduleName: $localize`:@@authoring.tree.write.module-name:Module name`,
  featureName: $localize`:@@authoring.tree.write.feature-name:Feature name`,
  create: $localize`:@@authoring.tree.write.create:Create`,
  save: $localize`:@@authoring.tree.write.save:Save`,
  cancel: $localize`:@@authoring.tree.write.cancel:Cancel`,
  saving: $localize`:@@authoring.tree.write.saving:Saving`,
  nameRequired: $localize`:@@authoring.tree.write.name-required:Enter a name.`,
  nameInvalid: $localize`:@@authoring.tree.write.name-invalid:Use a name of 1 to 200 characters.`,
  gone: $localize`:@@authoring.tree.write.gone:This node no longer exists.`,
  moveFailed: $localize`:@@authoring.tree.write.move-failed:The node was not moved`,
  retry: $localize`:@@authoring.tree.write.retry:Retry`,
  levelIncomplete: $localize`:@@authoring.tree.write.level-incomplete:Not every node at this level could be loaded, so nothing was moved.`,
  moduleKept: (title: string) =>
    $localize`:@@authoring.tree.write.module-kept:Module ${title}:title: was created. Trying again creates only the feature.`,
  created: (title: string) => $localize`:@@authoring.tree.write.created:Created ${title}:title:.`,
  renamed: (title: string) =>
    $localize`:@@authoring.tree.write.renamed:Renamed to ${title}:title:.`,
  deleted: (title: string) => $localize`:@@authoring.tree.write.deleted:Deleted ${title}:title:.`,
  moved: (title: string, position: number, count: number) =>
    $localize`:@@authoring.tree.write.moved:Moved ${title}:title:. It is now ${position}:position: of ${count}:count:.`,
};

/** The server's 422 reasons a person can act on; any other refusal keeps the server's sentence. */
const REASONS: Readonly<Record<string, string>> = {
  parent_not_found: $localize`:@@authoring.tree.write.parent-gone:The parent node no longer exists.`,
  parent_deleted: $localize`:@@authoring.tree.write.parent-gone:The parent node no longer exists.`,
  parent_kind_invalid: $localize`:@@authoring.tree.write.parent-kind:This kind of node cannot go under that parent.`,
  depth_exceeded: $localize`:@@authoring.tree.write.depth:The tree cannot go deeper than four levels.`,
  cycle: $localize`:@@authoring.tree.write.cycle:A node cannot be placed under itself.`,
  children_limit_exceeded: $localize`:@@authoring.tree.write.children-limit:This level already holds the most nodes allowed.`,
  position_taken: $localize`:@@authoring.tree.write.position-taken:Another node was added in the same place. Try again.`,
  incomplete: $localize`:@@authoring.tree.write.level-changed:The nodes at this level changed. Try again.`,
  not_a_sibling: $localize`:@@authoring.tree.write.level-changed:The nodes at this level changed. Try again.`,
  node_has_children: $localize`:@@authoring.tree.write.has-children:This node still has child nodes. Delete them first.`,
  node_has_items: $localize`:@@authoring.tree.write.has-items:This node still has checklist items. Remove them first.`,
};

/** What a refused tree write says; a 429 or 503 is shown by the retry panel instead. */
export function treeWriteMessage(error: ApiError): string {
  if (error.kind === 'forbidden') {
    return $localize`:@@authoring.tree.write.forbidden:You do not have permission to change the feature tree.`;
  }
  if (error.kind === 'unauthenticated') {
    return $localize`:@@authoring.tree.write.signed-out:Your session ended. Sign in again.`;
  }
  if (error.kind === 'not_found') {
    return $localize`:@@authoring.tree.write.not-found:This node no longer exists. The tree was reloaded.`;
  }
  if (error.kind === 'precondition_failed') {
    return $localize`:@@authoring.tree.write.stale:The tree changed while you were working. It was reloaded; check it and try again.`;
  }
  if (error.kind === 'network' || error.kind === 'timeout') {
    return $localize`:@@authoring.tree.write.network:The server could not be reached. Try again.`;
  }
  if (error.details.some((detail) => detail.path === '/title')) return TREE_WRITE_COPY.nameInvalid;
  for (const detail of error.details) {
    const sentence = REASONS[detail.reason];
    if (sentence) return sentence;
  }
  return error.message;
}
