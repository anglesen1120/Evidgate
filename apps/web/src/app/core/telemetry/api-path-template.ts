// 09.1.1-T9.1 (plans/features/09-web-ui §10 T9.1; owner brief: one trace id end to end):
// the API path *template* of a request, e.g. `/v1/projects/:id/runs`.
//
// A concrete API URL names a customer's project, run or artifact in its path, so it can never
// leave the app as an attribute. `apiPathTemplate` maps the URL onto the shape of the route
// the server actually served: the static words of the contract are kept, every other segment
// becomes `:id`. `KNOWN_API_SEGMENTS` is that set of static words; the spec reads
// `contracts/openapi.yaml` and fails when a path introduces a static word this set lacks, or the
// set keeps a word the contract no longer has, so an API addition cannot silently turn a whole
// path into `:id`s or leak a real word.
import { API_BASE_PATH } from '../http/api-origin';

/** The segment every non-static API path segment becomes. */
const ID_SEGMENT = ':id';

/** What an unparsable or non-API URL reports; it never carries any part of the input. */
export const UNPARSED_API_PATH = `${API_BASE_PATH}/unparsed`;

/**
 * Static words of the whole API surface in `contracts/openapi.yaml` (paths relative to `/v1`):
 * `/orgs/{o}/projects`, `/projects/{p}/runs`, `/runs/{r}/cancel`, `/permissions`, … The shell
 * calls the identity routes (`orgs`, `permissions`, `projects`) as well as the run routes, so the
 * set is the contract's, not only the six operations the web fixture records. Hand-maintained;
 * the drift check in `api-path-template.spec.ts` compares it with the contract in both directions.
 */
export const KNOWN_API_SEGMENTS: ReadonlySet<string> = new Set<string>([
  'accept',
  'activate',
  'agents',
  'agent-pools',
  'ai-credit',
  'ai-settings',
  'api-tokens',
  'approve',
  'artifact-kind-policy',
  'artifacts',
  'attempts',
  'audit',
  'auth',
  'authoring',
  'authorize',
  'callback',
  'cancel',
  'cancel-invite',
  'candidates',
  'case-import-mappings',
  'case-registrations',
  'cases',
  'changes',
  'changes:apply',
  'checklist-items',
  'ci',
  'claim',
  'close',
  'comparison',
  'complete',
  'confirm',
  'content',
  'context',
  'coverage',
  'decision',
  'decision-counts',
  'deploy-targets',
  'dev',
  'diff',
  'discard',
  'dismiss',
  'download',
  'download-url',
  'drafts',
  'dry-run',
  'email-provider',
  'environment-revisions',
  'environments',
  'estimate',
  'events',
  'evidence-revisions',
  'execution-plan',
  'export',
  'files',
  'finalize',
  'fixtures',
  'head',
  'generated-scripts',
  'generations',
  'healing',
  'heartbeat',
  'hosted-origins',
  'hosted-runs',
  'hosted-workers',
  'import',
  'import-preview',
  'incidents',
  'ingest-tokens',
  'inputs',
  'intakes',
  'invite-token',
  'issues',
  'item',
  'jobs',
  'label',
  'ledger',
  'link',
  'links',
  'logout',
  'magic-link',
  'manifests',
  'manual-runs',
  'me',
  'manual-cases',
  'memberships',
  'nodes',
  'notification-preferences',
  'oidc',
  'optin-requests',
  'orgs',
  'pending',
  'permissions',
  'policies',
  'policy-activation',
  'preview',
  'projects',
  'providers',
  'pull-request',
  'quarantine',
  'reject',
  'release',
  'releases',
  'relink',
  'reorder',
  'reports',
  'reprocess',
  'request',
  'requirements',
  'rerun',
  'resend',
  'resolve',
  'resources',
  'restore',
  'results',
  'retention',
  'retire',
  'revision',
  'revisions',
  'revoke',
  'revoke-all',
  'role-prompt-templates',
  'role-profiles',
  'roles',
  'rotate',
  'runs',
  'security-events',
  'service-identities',
  'session',
  'sessions',
  'shared-report',
  'shares',
  'sign-up',
  'spec-section',
  'stability-check',
  'start',
  'state',
  'suite-revisions',
  'suites',
  'summary',
  'support-grants',
  'switch',
  'sync',
  'templates',
  'testability',
  'token',
  'tracker',
  'tracker-bugs',
  'tracker-connections',
  'tracker-item-links',
  'tree',
  'upload-policy',
  'upload-url',
  'usage',
  'users',
  'verify',
  'versions',
  'waivers',
  'webhook-deliveries',
  'webhook-endpoints',
  'webhooks',
  'write-consent',
]);

/**
 * The route template for `url` resolved against `pageHref`, e.g.
 * `/v1/projects/:id/runs`. Query strings and fragments are dropped with the URL parse, empty
 * segments are collapsed, and any input that does not parse or whose path is not `/v1` or
 * under it reports `UNPARSED_API_PATH`.
 */
export function apiPathTemplate(url: string, pageHref: string): string {
  let pathname: string;
  try {
    ({ pathname } = new URL(url, pageHref));
  } catch {
    return UNPARSED_API_PATH;
  }
  if (pathname !== API_BASE_PATH && pathname.startsWith(`${API_BASE_PATH}/`) === false) {
    return UNPARSED_API_PATH;
  }
  const segments = pathname.split('/').filter((segment) => segment !== '');
  // `segments[0]` is the `v1` of the base path itself.
  const rest = segments.slice(1);
  if (rest.length === 0) {
    return API_BASE_PATH;
  }
  const templated = rest.map((segment) => (KNOWN_API_SEGMENTS.has(segment) ? segment : ID_SEGMENT));
  return `${API_BASE_PATH}/${templated.join('/')}`;
}
