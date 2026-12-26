// Spectral custom function (no imports — spectral loads functions in isolation).
// 00 §9.1: "Mutations that create resources or side effects require
// Idempotency-Key". The exemption list below is grounded in 00 (and 02 §4 for
// ci/token) and mirrored in contracts/README.md — extend it only with a
// justification from the plan contracts.
var IDEMPOTENCY_EXEMPT = {
  'post /ci/token':
    'a successful exchange mints a fresh credential; a bearer token must never be cached for replay',
  'post /projects/{p}/ingest-tokens':
    'the response carries a one-time secret and is never replayed, so no key can be honoured (00 §5.7 S3, 02.4.2)',
  'post /projects/{p}/api-tokens':
    'the response carries a one-time secret and is never replayed, so no key can be honoured (00 §5.7 S3, 02.4.4)',
  'post /orgs/{o}/service-identities':
    'the response carries the one-time private key and is never replayed, so no key can be honoured (00 §5.7 S3, 02.5.1)',
  'delete /service-identities/{s}':
    'revocation is a row state: the first call sets revoked_at and every repeat answers the same 204 without a second audit row (02.5.1)',
  'post /agents/token':
    'a successful exchange mints a fresh credential from a single-use assertion; a bearer token is never cached for replay (02.5.1)',
  'post /hosted-workers/token':
    'as the agent exchange: every success mints a fresh token from a single-use assertion and no bearer token is stored for replay',
  'post /ingest-tokens/{t}/rotate':
    'the response carries a one-time secret and is never replayed, so no key can be honoured (00 §5.7 S3, 02.4.2)',
  'post /projects/{p}/authoring/reports/{r}/shares':
    'the response carries a one-time secret and is never replayed, so no key can be honoured; a retried create mints a second link (13.10.3)',
  'delete /projects/{p}/authoring/reports/{r}/shares/{s}':
    'revocation is a row state: the first call sets revoked_at and every repeat answers the same 204 without a second audit row, so a key could change nothing (13.10.3)',
  'post /projects/{p}/authoring/generations/estimate':
    'a read expressed as POST because it takes the create body: nothing is stored, held or sent, so a replay can change nothing (13.3.1)',
  'post /projects/{p}/case-registrations':
    'content idempotent: cases are keyed by evidgate.id, revisions by hash and suites by slug, so the same tree writes no catalog or audit row (03.4.3)',
  'post /projects/{p}/generated-scripts/context':
    'a read expressed as POST because it takes a body: it stores no resource and sends nothing, so a replay only writes another read audit row (13.5.1)',
  'post /projects/{p}/tracker-connections/{provider}/authorize':
    'no connection is created: the route draws a one-time consent state and answers the tracker URL, so a retry mints a fresh state and only the callback that consumes one can bind (13.10.4)',
  'post /projects/{p}/tracker-connections/{c}/import-preview':
    'the preview reads one provider page and stores nothing, so a replay can change nothing (13.10.4)',
  'post /projects/{p}/tracker-connections/{c}/import':
    'the import upserts on (connection, provider id) and appends a requirement version only for a changed normalized body hash, so a replay creates no second row or version (13.10.4)',
  'post /projects/{p}/tracker-connections/{c}/write-consent':
    'no connection changes: the route draws a one-time consent state and answers the tracker URL, so a retry mints a fresh state and only the callback that consumes one can enable writing (13.10.4)',
  'post /projects/{p}/tracker/issues/preview':
    'a read expressed as POST because it names the source: nothing is stored or sent to the tracker, so a replay can change nothing (13.10.4)',
  'post /runs/{r}/events':
    'per-event event_id dedupe is the arbiter; a batch-level key cannot cover per-event acks (00 §9.4)',
  'post /drafts/{d}/pull-request': 'idempotent by (branch, commit) per 00 §9.3',
  'post /jobs/{j}/heartbeat':
    'naturally idempotent — the server extends only the current epoch (00 §9.3)',
  'post /projects/{p}/policies':
    'the RFC 8785 content hash is the idempotency key: an identical body returns the stored revision (07.1.1 §5)',
  'put /projects/{p}/retention':
    'naturally idempotent: the same body upserts the same two windows on (org_id, project_id), so a replay creates no second row and cannot change the answer (06.4.1 §5)',
  'put /projects/{p}/artifact-kind-policy/{kind}':
    'naturally idempotent: the same body upserts the same five-knob row on (org_id, project_id, kind), so a replay creates no second row and cannot change the answer',
  'put /orgs/{o}/notification-preferences':
    'naturally idempotent under If-Match: the same body writes the same value on (org_id, category), the second save is a no-op at the same version, and a stale tag is 412 (02.10.1)',
  'post /webhooks/email-provider':
    'idempotent by the provider event id: a redelivery answers the same 204 and another body under one id is 409, so no client key applies (02.10.1)',
  'post /auth/magic-link/request':
    'no resource is created: the route answers the same 202 and stages a short-lived __Host-evidgate_magic cookie, so a repeat rewrites only the browser own cookie (02.3.4)',
  'post /auth/magic-link/verify':
    'one magic-link cookie buys one verification and the token is consumed once, so a replay answers the same 401 token_invalid and writes no second session (02.3.4)',
  'post /auth/sign-up':
    'no resource is created: the answer is a state cookie and the provider authorization URL, and a repeat replaces the browser own pending state (02.12.1)',
  'post /auth/invite-token':
    'no resource is created: the route validates the presented token and stages it in a short-lived __Host- cookie, so a repeat writes the same cookie (02.3.1-T2 Q1)',
  'post /auth/link/{provider}':
    'no resource is created: the answer is a state cookie and the provider authorization URL, and a repeat replaces the browser own pending state (02.3.1-T2 Q4)',
  'delete /auth/link/pending':
    'DELETE is idempotent by contract: the answer is 204 whether or not a staged link existed (02.3.1-T2 Q4)',
  'delete /api-tokens/{t}':
    'revocation is a row state: the first call sets revoked_at and every repeat answers the same 204 on the dead row, so a key could change nothing (02.4.4)',
  'post /auth/link/confirm':
    'one staged-link cookie buys one confirmation and is deleted on every terminal outcome, so a replay cannot write a second identity; the store converges on already_linked (02.3.1-T2 Q4, AC6)',
  'delete /auth/sessions/{s}':
    'revocation is a row state: the first call sets revoked_at and every repeat answers the same 404 not_found on a dead row, so no key could change the answer (02.3.2-T2.1 §5)',
  'post /auth/sessions/revoke-all':
    'naturally idempotent: revoking an already revoked row changes nothing and the answer is the same 204 (02.3.2-T2.1 §5)',
  'post /auth/users/{u}/sessions/revoke-all':
    'naturally idempotent: a repeat finds no live row of the target, answers the same 204 and writes no second audit row (02.3.2 §5)',
  'post /auth/logout':
    'naturally idempotent: the session row is revoked once and replaying the old cookie is 401 session_revoked, so a key could not change the outcome (02.3.2-T2.1 §5, AC8)',
  'post /dev/session':
    'no resource is created: the route sets the session cookies of one fixed development user, so a repeat only replaces the caller own session (Development-only route)',
  'patch /me':
    'the body sets one column to one of two values, so a repeat writes the same state, and the If-Match version makes a replay of the already-applied version answer 412 precondition_failed instead of applying twice (02.3.1-T3)',
  'post /projects/{p}/webhook-endpoints':
    'the response carries the one-time signing secret and is never replayed, so no key can be honoured; a retried create is a second endpoint or is refused as a duplicate URL (07.6.3)',
  'patch /projects/{p}/webhook-endpoints/{e}':
    'the If-Match version makes a replay of the already-applied version answer 412 precondition_failed instead of applying twice (07.6.3)',
  'delete /projects/{p}/webhook-endpoints/{e}':
    'deletion is a row state: the first call sets state deleted and a repeat answers 404 not_found on the dead row without a second audit row, so a key could change nothing (07.6.3)',

  'delete /projects/{p}/hosted-origins/{origin}':
    'deletion is a row state: the first call sets removed_at and a repeat answers 404 not_found on the dead row without a second audit row, so a key could change nothing',
};

module.exports = function evgIdempotency(targetVal, opts, ctx) {
  var results = [];
  if (!targetVal || !ctx || !ctx.path) return results;
  var method = String(ctx.path[ctx.path.length - 1]).toLowerCase();
  if (!/^(post|put|patch|delete)$/.test(method)) return results;
  var path = String(ctx.path[ctx.path.length - 2]);
  var key = method + ' ' + path;
  var params = (targetVal.parameters || []).concat(
    ctx.documentInventory && ctx.documentInventory.unresolved
      ? ((ctx.documentInventory.unresolved.paths || {})[path] || {}).parameters || []
      : [],
  );
  var hasKey = params.some(function (p) {
    if (!p) return false;
    if (p.$ref === '#/components/parameters/IdempotencyKey') return true;
    return p.in === 'header' && /^idempotency-key$/i.test(p.name || '');
  });
  if (!hasKey && !IDEMPOTENCY_EXEMPT[key]) {
    results.push({
      message:
        'mutation requires Idempotency-Key (00 §9.1) or a documented exemption; ' +
        'exemptions: ' +
        Object.keys(IDEMPOTENCY_EXEMPT).join(', '),
    });
  }
  return results;
};
