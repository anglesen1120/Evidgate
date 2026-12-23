// The authoring generation routes the dev fixtures answer, kept in their own module so the
// hand-written route table stays within its size limit. Generation, intake and manual case reads
// answer by their own body id first (a fixed id per scenario), else by variant; the rest answer by
// variant alone.
import type { FixtureRoute } from './fixture-routes';

export const GENERATION_ROUTES: readonly FixtureRoute[] = [
  {
    operationId: 'getAuthoringInputUploadPolicy',
    method: 'GET',
    path: '/projects/{p}/authoring/inputs/upload-policy',
  },
  {
    operationId: 'createAuthoringInputUploadUrl',
    method: 'POST',
    path: '/projects/{p}/authoring/inputs/upload-url',
  },
  {
    operationId: 'completeAuthoringInput',
    method: 'POST',
    path: '/projects/{p}/authoring/inputs/{a}/complete',
  },
  { operationId: 'getAuthoringInput', method: 'GET', path: '/projects/{p}/authoring/inputs/{a}' },
  { operationId: 'listRolePromptTemplates', method: 'GET', path: '/role-prompt-templates' },
  {
    operationId: 'createAuthoringIntake',
    method: 'POST',
    path: '/projects/{p}/authoring/intakes',
  },
  {
    operationId: 'getAuthoringIntake',
    method: 'GET',
    path: '/projects/{p}/authoring/intakes/{i}',
    idKeyParameter: 'i',
    idKeyField: 'intake_id',
  },
  {
    operationId: 'estimateAuthoringGeneration',
    method: 'POST',
    path: '/projects/{p}/authoring/generations/estimate',
  },
  {
    operationId: 'createAuthoringGeneration',
    method: 'POST',
    path: '/projects/{p}/authoring/generations',
  },
  {
    operationId: 'getAuthoringGeneration',
    method: 'GET',
    path: '/projects/{p}/authoring/generations/{g}',
    idKeyParameter: 'g',
    idKeyField: 'generation_id',
  },
  {
    operationId: 'cancelAuthoringGeneration',
    method: 'POST',
    path: '/projects/{p}/authoring/generations/{g}/cancel',
  },
  {
    operationId: 'acceptAuthoringGeneration',
    method: 'POST',
    path: '/projects/{p}/authoring/generations/{g}/accept',
  },
  {
    operationId: 'listChecklistItems',
    method: 'GET',
    path: '/projects/{p}/authoring/checklist-items',
  },
];
