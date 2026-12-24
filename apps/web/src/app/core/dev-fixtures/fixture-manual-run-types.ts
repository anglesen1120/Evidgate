// SDK aliases for the manual-run fixture scenario, kept in one place so the seed and the scenario
// import them without repeating the long names.

import type {
  ManualOutcomeCountsDto,
  ManualResultDto,
  ManualResultFileDto,
  ManualRunCaseDto,
} from '@evidgate/sdk';

export type { ManualOutcomeCountsDto, ManualResultDto, ManualResultFileDto, ManualRunCaseDto };

export type OutcomeStatus = ManualResultDto['status'];
