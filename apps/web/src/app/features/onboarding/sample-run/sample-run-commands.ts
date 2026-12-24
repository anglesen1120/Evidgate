// The commands of `docs/quickstart/local-runs.md` with this project filled in. Placeholders stay
// placeholders: the token is never part of the text.

const UNSAFE_TEXT = /[\p{Cc}\p{Cf}\u2028\u2029']/gu;

export function buildSampleRunCommands(projectId: string): string {
  return [
    `# ${$localize`:@@onboarding.sample.command-url:Use your Evidgate API root, without /v1.`}`,
    `export EVIDGATE_API_URL='<evidgate-api-url>'`,
    `export EVIDGATE_PROJECT='${projectId.replace(UNSAFE_TEXT, '')}'`,
    `export EVIDGATE_SPOOL_DIR='.evidgate/spool'`,
    `# ${$localize`:@@onboarding.sample.command-token:Inject EVIDGATE_INGEST_TOKEN from your secret store. Never paste its value into a script or file.`}`,
    '',
    'evidgate run \\',
    `  --suite-revision '<suite-revision-id>' \\`,
    `  --environment-revision-id '<environment-revision-id>'`,
  ].join('\n');
}
