// The five-step workflow of the generation screen: an index of places, never a completion measure.

export const GENERATION_STAGES = ['input', 'estimate', 'progress', 'review', 'cases'] as const;

export type GenerationStage = (typeof GENERATION_STAGES)[number];

export const GENERATION_STAGE_LABELS: Readonly<Record<GenerationStage, string>> = {
  input: $localize`:@@authoring.generation.stage-input:1 · Input`,
  estimate: $localize`:@@authoring.generation.stage-estimate:2 · Credit estimate`,
  progress: $localize`:@@authoring.generation.stage-progress:3 · Progress`,
  review: $localize`:@@authoring.generation.stage-review:4 · Checklist review`,
  cases: $localize`:@@authoring.generation.stage-cases:5 · Test cases`,
};

export function isGenerationStage(value: unknown): value is GenerationStage {
  return GENERATION_STAGES.some((stage) => stage === value);
}
