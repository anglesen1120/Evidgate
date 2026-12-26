using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Catalog.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Isolation.Tests.Api;

/// <summary>One seeded member: who the stand-in authenticator is told the caller is, and what they hold.</summary>
/// <param name="Label">The role combination's name, e.g. <c>qa_engineer+test_maintainer</c>; the same label exists in both orgs.</param>
/// <param name="UserId">The user id the member header carries.</param>
/// <param name="Email">The member's address (the same local text in both orgs).</param>
/// <param name="MembershipId">The active membership in the org.</param>
/// <param name="RoleCodes">The built-in role codes the membership holds, in grant order.</param>
public sealed record IsolationUser(string Label, Guid UserId, string Email, Guid MembershipId, IReadOnlyList<string> RoleCodes);

/// <summary>A role a membership holds, addressable by <c>DELETE /v1/orgs/{o}/memberships/{m}/roles/{r}</c>.</summary>
/// <param name="MembershipId">The membership (<c>{m}</c>).</param>
/// <param name="RoleId">The role (<c>{r}</c>).</param>
public sealed record IsolationRoleGrant(Guid MembershipId, Guid RoleId);

/// <summary>One seeded project and every object id under it.</summary>
public sealed class IsolationProject
{
    /// <summary>The project id (<c>{p}</c>).</summary>
    public required Guid Id { get; init; }

    /// <summary>The slug — identical in both orgs (<c>web</c>, <c>api</c>).</summary>
    public required string Slug { get; init; }

    /// <summary>An active ingest token (<c>{t}</c>).</summary>
    public required Guid ActiveTokenId { get; init; }

    /// <summary>The active token's one-time secret (a synthetic per-run value, never persisted in clear).</summary>
    public required string ActiveTokenSecret { get; init; }

    /// <summary>A revoked ingest token (<c>{t}</c>), revoked through <c>DELETE /v1/ingest-tokens/{t}</c>.</summary>
    public required Guid RevokedTokenId { get; init; }

    /// <summary>The revoked token's one-time secret (a synthetic per-run value; <c>POST /v1/ci/token</c> must refuse it).</summary>
    public required string RevokedTokenSecret { get; init; }

    /// <summary>The project's API tokens (<c>{t}</c>), the second one revoked through <c>DELETE /v1/api-tokens/{t}</c>.</summary>
    public required IReadOnlyList<Guid> ApiTokenIds { get; init; }

    public required Guid WebhookEndpointId { get; init; }

    /// <summary>A real <c>ci_producer</c> JWT bound to this org and project (<c>POST /v1/ci/token</c>).</summary>
    public required string CiProducerJwt { get; init; }

    /// <summary>The test cases (<c>{c}</c>), in file-path order; at least three, so a list pages at limit 1 or 2.</summary>
    public required IReadOnlyList<Guid> CaseIds { get; init; }

    /// <summary>One case revision per case, aligned with <see cref="CaseIds"/> (the first of <see cref="CaseRevisions"/>).</summary>
    public required IReadOnlyList<Guid> CaseRevisionIds { get; init; }

    /// <summary>Every revision of each case, aligned with <see cref="CaseIds"/>; at least two per case, so the list pages.</summary>
    public required IReadOnlyList<IReadOnlyList<Guid>> CaseRevisions { get; init; }

    /// <summary>The suites (<c>{s}</c>): <c>smoke</c> then <c>regression</c>.</summary>
    public required IReadOnlyList<Guid> SuiteIds { get; init; }

    /// <summary>One suite revision per suite (<c>{r}</c> of <c>/suite-revisions/{r}</c>), aligned with <see cref="SuiteIds"/>.</summary>
    public required IReadOnlyList<Guid> SuiteRevisionIds { get; init; }

    /// <summary>The fixtures (<c>{f}</c> of <c>/v1/fixtures/{f}</c>): <c>users</c> then <c>orders</c>.</summary>
    public required IReadOnlyList<Guid> FixtureIds { get; init; }

    /// <summary>The revision of environment <see cref="IsolationWorld.EnvironmentKey"/> (<c>{id}</c> of <c>/environment-revisions/{id}</c>).</summary>
    public required Guid EnvironmentRevisionId { get; init; }

    /// <summary>The project's policy revision (<c>{id}</c> of <c>/v1/policies/{id}</c>).</summary>
    public required Guid PolicyRevisionId { get; init; }

    /// <summary>The project's manifest.</summary>
    public required Guid ManifestId { get; init; }

    /// <summary>
    /// The project's release (<c>{id}</c> of <c>/v1/releases/{id}</c> and of <c>/v1/releases/{id}/runs</c>): one
    /// <c>web</c> component at a fixed digest, created <c>active</c> through the create route so a cross-tenant read
    /// or bind names a real row instead of writing one into the world.
    /// </summary>
    public required Guid ReleaseId { get; init; }

    /// <summary>The project's releases, <see cref="ReleaseId"/> first: at least two, so <c>GET /v1/projects/{p}/releases</c> pages at limit 1.</summary>
    public required IReadOnlyList<Guid> ReleaseIds { get; init; }

    /// <summary>
    /// The project's runs (<c>{r}</c> of <c>/v1/runs/{r}</c>), all created from <see cref="ManifestId"/> (05.3.1):
    /// at least two, so <c>GET /v1/projects/{p}/runs</c> pages at limit 1 (05.2.2-T2). The first carries a
    /// body-only <c>branch</c>/<c>main</c> ref, so the <c>?ref_name=main</c> filter has a matching row per project.
    /// </summary>
    public required IReadOnlyList<Guid> RunIds { get; init; }

    /// <summary>The first run (<c>{r}</c> of <c>/v1/runs/{r}</c>), created from <see cref="ManifestId"/> (05.3.1); <see cref="RunIds"/>[0].</summary>
    public Guid RunId => RunIds[0];

    /// <summary>Incidents from the second run, ordered by id within their shared creation instant.</summary>
    public required IReadOnlyList<Guid> IncidentIds { get; init; }

    /// <summary>Two healing candidates of the first incident.</summary>
    public required IReadOnlyList<Guid> CandidateIds { get; init; }

    /// <summary>The project's waivers (<c>{w}</c> of <c>/v1/waivers/{w}/…</c>), in seeding order; at least two, so the list pages.</summary>
    public required IReadOnlyList<Guid> WaiverIds { get; init; }

    /// <summary>The first waiver (<c>{w}</c>), requested by the org's admin; <see cref="WaiverIds"/>[0].</summary>
    public Guid WaiverId => WaiverIds[0];

    /// <summary>The project's quarantine entries (<c>{q}</c> of <c>/v1/quarantine/{q}</c>), in seeding order; at least two, so the list pages.</summary>
    public required IReadOnlyList<Guid> QuarantineIds { get; init; }

    /// <summary>The first quarantine entry (<c>{q}</c>), created by the org's <c>test_maintainer</c>; <see cref="QuarantineIds"/>[0].</summary>
    public Guid QuarantineEntryId => QuarantineIds[0];

    /// <summary>The project's pending imported identities (<c>{m}</c> of <c>/v1/case-import-mappings/{m}</c>).</summary>
    public required IReadOnlyList<Guid> CaseImportIds { get; init; }

    /// <summary>
    /// The project's feature-tree nodes (<c>{n}</c> of <c>/v1/projects/{p}/authoring/nodes/{n}</c>), root first:
    /// a <c>module</c> root, a <c>feature</c> child and a <c>category</c> grandchild — the ladder of 13.1.1 AC1,
    /// where only a <c>category</c>/<c>sub_category</c> may hold checklist items — so the tree list pages at
    /// limit 1 (13.1.1-T2).
    /// </summary>
    public required IReadOnlyList<Guid> AuthoringNodeIds { get; init; }

    /// <summary>The root <c>module</c> node (<c>{n}</c>); <see cref="AuthoringNodeIds"/>[0].</summary>
    public Guid AuthoringRootNodeId => AuthoringNodeIds[0];

    /// <summary>The deepest node, the <c>category</c> the checklist item hangs off; <see cref="AuthoringNodeIds"/>[2].</summary>
    public Guid AuthoringChildNodeId => AuthoringNodeIds[2];

    /// <summary>The project's checklist item (<c>{i}</c> of <c>…/authoring/checklist-items/{i}</c>), under the <c>category</c> node.</summary>
    public required Guid AuthoringItemId { get; init; }

    /// <summary>The project's manual test case (<c>{m}</c> of <c>…/authoring/manual-cases/{m}</c>), under <see cref="AuthoringItemId"/>.</summary>
    public required Guid AuthoringManualCaseId { get; init; }

    /// <summary>The project's second root <c>module</c> node: the tree list pages at limit 1 (13.1.1-T2).</summary>
    public required Guid AuthoringSecondRootNodeId { get; init; }

    /// <summary>The project's second checklist item, listed after <see cref="AuthoringItemId"/>.</summary>
    public required Guid AuthoringSecondItemId { get; init; }

    /// <summary>The project's second manual test case, listed after <see cref="AuthoringManualCaseId"/>.</summary>
    public required Guid AuthoringSecondManualCaseId { get; init; }

    /// <summary>The project's requirement (<c>{r}</c> of <c>…/authoring/requirements/{r}</c>), created through the route.</summary>
    public required Guid AuthoringRequirementId { get; init; }

    /// <summary>The project's second requirement: the requirement list pages at limit 1.</summary>
    public required Guid AuthoringSecondRequirementId { get; init; }

    /// <summary>
    /// A persisted link of <see cref="AuthoringRequirementId"/> to <see cref="AuthoringItemId"/>
    /// (<c>{l}</c> of <c>…/authoring/requirements/{r}/links/{l}</c>); the unlink probes never delete it.
    /// </summary>
    public required Guid AuthoringRequirementLinkId { get; init; }

    /// <summary>
    /// A second persisted link of <see cref="AuthoringRequirementId"/>, to <see cref="AuthoringSecondItemId"/>: the one
    /// the unlink route's authorized control removes.
    /// </summary>
    public required Guid AuthoringRequirementDisposableLinkId { get; init; }

    /// <summary>The head version of <see cref="AuthoringRequirementId"/> as the create answered it: the pin a link names.</summary>
    public required Guid AuthoringRequirementVersionId { get; init; }

    /// <summary>
    /// The project's newest <c>authoring_version</c> id (13.1.1-T3): <c>{v}</c> of
    /// <c>…/authoring/versions/{v}</c> (route 23) and of <c>…/authoring/versions/{v}/restore</c> (route 24).
    /// </summary>
    public required Guid AuthoringVersionId { get; init; }

    /// <summary>
    /// The project's queued change: a pending comment on <see cref="AuthoringItemId"/>, produced through the queue
    /// route — <c>{c}</c> of <c>…/authoring/changes/{c}</c> and of <c>…/changes/{c}/discard</c>.
    /// </summary>
    public required Guid AuthoringChangeId { get; init; }

    /// <summary>
    /// The project's recorded text intake, produced through the intake route — <c>{i}</c> of
    /// <c>…/authoring/intakes/{i}</c>.
    /// </summary>
    public required Guid AuthoringIntakeId { get; init; }

    /// <summary>
    /// The project's requirement-input artifact, inserted by the owner connection with no run — <c>{a}</c> of
    /// <c>…/authoring/inputs/{a}</c> and of <c>…/authoring/inputs/{a}/complete</c>.
    /// </summary>
    public required Guid AuthoringInputArtifactId { get; init; }

    /// <summary>The project's queued generation, inserted by the owner connection — <c>{g}</c> of the generation detail, cancel and accept routes.</summary>
    public required Guid AuthoringGenerationId { get; init; }

    /// <summary>
    /// The project's drafts (<c>{d}</c> of <c>/v1/drafts/{d}</c>), in seeding order: at least two, so the project
    /// list pages at limit 1 (03.6.1), and the object routes name a real row instead of a random id alone.
    /// </summary>
    public required IReadOnlyList<Guid> DraftIds { get; init; }

    /// <summary>The project's persisted test report (<c>{r}</c> of <c>…/authoring/reports/{r}</c>), inserted by the owner connection.</summary>
    public required Guid ReportId { get; init; }

    /// <summary>The job key that published <see cref="ReportId"/> (<c>{j}</c> of <c>…/authoring/reports/jobs/{j}</c>).</summary>
    public required Guid ReportJobId { get; init; }

    /// <summary>A live share link of <see cref="ReportId"/> (<c>{s}</c> of <c>…/shares/{s}</c>).</summary>
    public required Guid ReportShareId { get; init; }

    /// <summary>A second link of the same report, revoked by the caller's own positive control.</summary>
    public required Guid ReportDisposableShareId { get; init; }

    /// <summary>The project's manual runs (<c>{r}</c> of <c>/v1/manual-runs/{r}</c>), in seeding order: at least two, so the list pages at limit 1.</summary>
    public required IReadOnlyList<Guid> ManualRunIds { get; init; }

    /// <summary>One pinned case of each run, aligned with <see cref="ManualRunIds"/>.</summary>
    public required IReadOnlyList<Guid> ManualRunCaseIds { get; init; }

    /// <summary>The first manual run (<c>{r}</c>); <see cref="ManualRunIds"/>[0].</summary>
    public Guid ManualRunId => ManualRunIds[0];

    /// <summary>The pinned case of the first run (<c>run_case_id</c> of the result body); <see cref="ManualRunCaseIds"/>[0].</summary>
    public Guid ManualRunCaseId => ManualRunCaseIds[0];

    /// <summary>The approved manual test case the create route pins for a positive control.</summary>
    public required Guid ManualRunApprovedCaseId { get; init; }

    /// <summary>
    /// One ready file of the first run's pinned case, inserted by the owner connection, owned by the org admin —
    /// <c>{a}</c> of <c>…/manual-runs/{r}/cases/{c}/files/{a}/complete</c>, whose own control answers the stored outcome.
    /// </summary>
    public required Guid ManualEvidenceArtifactId { get; init; }

    /// <summary>The inputs the project's generated scripts were registered from, over <see cref="ManualRunApprovedCaseId"/>.</summary>
    public required ScriptRegistration ScriptRegistration { get; init; }

    /// <summary>Two registered generated scripts with an unbound step (<c>{s}</c>).</summary>
    public required IReadOnlyList<Guid> GeneratedScriptIds { get; init; }

    /// <summary>
    /// One ready page file of the first generated script, inserted by the owner connection, owned by the org admin —
    /// <c>{a}</c> of <c>…/generated-scripts/{s}/artifacts/{a}/complete</c>, whose own control answers the stored outcome.
    /// </summary>
    public required Guid ScriptFileArtifactId { get; init; }

    /// <summary>A third generated script whose one step is bound, so approval succeeds (<c>{s}</c> of the approve probe).</summary>
    public required Guid ApprovableScriptId { get; init; }

    /// <summary>The stored content hash of <see cref="ApprovableScriptId"/>, sent as the approve body.</summary>
    public required string ApprovableContentHash { get; init; }

    /// <summary>A fourth generated script with one bound step and an approved revision, so the revision read succeeds.</summary>
    public required Guid ApprovedScriptId { get; init; }

    /// <summary>The project's custom role profile (<c>{id}</c> of <c>…/role-profiles/{id}</c>), inserted by the owner connection.</summary>
    public required Guid RoleProfileId { get; init; }

    /// <summary>
    /// A soft-deleted leaf <c>sub_category</c> node under <see cref="AuthoringChildNodeId"/> — the tombstone route 6
    /// restores (13.1.1-T3).
    /// </summary>
    public required Guid AuthoringDeletedNodeId { get; init; }

    /// <summary>The version <see cref="AuthoringDeletedNodeId"/> keeps while soft-deleted: the <c>If-Match</c> route 6 needs (AC19).</summary>
    public required int AuthoringDeletedNodeVersion { get; init; }

    /// <summary>A soft-deleted checklist item that holds no case — the tombstone route 11 restores (13.1.1-T3).</summary>
    public required Guid AuthoringDeletedItemId { get; init; }

    /// <summary>The version <see cref="AuthoringDeletedItemId"/> keeps: the <c>If-Match</c> route 11 needs (AC19).</summary>
    public required int AuthoringDeletedItemVersion { get; init; }

    /// <summary>A soft-deleted manual test case under <see cref="AuthoringSecondItemId"/> — the tombstone route 18 restores (13.1.1-T3).</summary>
    public required Guid AuthoringDeletedManualCaseId { get; init; }

    /// <summary>The version <see cref="AuthoringDeletedManualCaseId"/> keeps: the <c>If-Match</c> route 18 needs (AC19).</summary>
    public required int AuthoringDeletedManualCaseVersion { get; init; }
}

/// <summary>One seeded org: its admin, members, projects and every id a route can name.</summary>
public sealed class IsolationOrg
{
    /// <summary>The org id (<c>{o}</c>).</summary>
    public required Guid Id { get; init; }

    /// <summary>The org slug (<c>acme</c> or <c>acme-2</c>; the display name is <c>Acme</c> in both).</summary>
    public required string Slug { get; init; }

    /// <summary>The founder (label <c>tenant_admin</c>), holding <c>tenant_admin</c> + <c>release_approver</c> as the create route grants them.</summary>
    public required IsolationUser Admin { get; init; }

    /// <summary>The non-admin members, one per built-in role combination.</summary>
    public required IReadOnlyList<IsolationUser> Members { get; init; }

    /// <summary>A pending invite created through <c>POST /v1/orgs/{o}/memberships</c> (no user bound yet).</summary>
    public required Guid PendingInviteMembershipId { get; init; }

    /// <summary>
    /// Every invite address the org owns: the shared <c>invitee@example.test</c>, plus org A's own
    /// <c>invitee-a@example.test</c> (org B has only the shared one). The platform-scope check's live
    /// org-A-only address set (02.9.1-T3.2 AC5, CR2).
    /// </summary>
    public required IReadOnlyList<string> InviteEmails { get; init; }

    /// <summary>The extra role granted through <c>POST /v1/orgs/{o}/memberships/{m}/roles</c>; the DELETE target.</summary>
    public required IsolationRoleGrant ExtraGrant { get; init; }

    /// <summary>The two projects, slugs <c>web</c> then <c>api</c>.</summary>
    public required IReadOnlyList<IsolationProject> Projects { get; init; }

    /// <summary>
    /// The org's three support grants (<c>{g}</c>), owner-seeded because the request route is the operator's and is not
    /// mapped. [0] and [1] are <c>requested</c> and distinct so the approve and revoke probes never share a row; [2]
    /// is already past its expiry. Nothing in this suite approves one, so the list walk reads the same three states
    /// every time it runs.
    /// </summary>
    public required IReadOnlyList<Guid> SupportGrantIds { get; init; }

    /// <summary>The org's one agent pool, parent of <see cref="ServiceIdentityIds"/>.</summary>
    public required Guid AgentPoolId { get; init; }

    /// <summary>
    /// Two agent service identities of <see cref="AgentPoolId"/>, owner-seeded so the object-id probes and the list
    /// walk have real rows. Nothing in this suite revokes one, so the list reads the same rows every run.
    /// </summary>
    public required IReadOnlyList<Guid> ServiceIdentityIds { get; init; }

    /// <summary>The role ids this org can name: the built-in catalogue (custom roles are off, see <see cref="IsolationWorld.CustomRoleId"/>).</summary>
    public required IReadOnlyDictionary<string, Guid> RoleIds { get; init; }

    /// <summary>The environment key every project has a revision of.</summary>
    public string EnvironmentKey { get; } = IsolationWorld.EnvironmentKey;

    /// <summary>Admin first, then <see cref="Members"/>.</summary>
    public IReadOnlyList<IsolationUser> Users => [Admin, .. Members];

    /// <summary>Every membership of the org: the users' and the pending invite.</summary>
    public IReadOnlyList<Guid> MembershipIds => [.. Users.Select(u => u.MembershipId), PendingInviteMembershipId];

    /// <summary>Every active ingest-token id.</summary>
    public IReadOnlyList<Guid> ActiveTokenIds => [.. Projects.Select(p => p.ActiveTokenId)];

    /// <summary>Every revoked ingest-token id.</summary>
    public IReadOnlyList<Guid> RevokedTokenIds => [.. Projects.Select(p => p.RevokedTokenId)];

    /// <summary>Every test-case id.</summary>
    public IReadOnlyList<Guid> CaseIds => [.. Projects.SelectMany(p => p.CaseIds)];

    /// <summary>Every case-revision id.</summary>
    public IReadOnlyList<Guid> CaseRevisionIds => [.. Projects.SelectMany(p => p.CaseRevisions).SelectMany(r => r)];

    /// <summary>Every suite id.</summary>
    public IReadOnlyList<Guid> SuiteIds => [.. Projects.SelectMany(p => p.SuiteIds)];

    /// <summary>Every suite-revision id.</summary>
    public IReadOnlyList<Guid> SuiteRevisionIds => [.. Projects.SelectMany(p => p.SuiteRevisionIds)];

    /// <summary>Every environment-revision id.</summary>
    public IReadOnlyList<Guid> EnvironmentRevisionIds => [.. Projects.Select(p => p.EnvironmentRevisionId)];

    /// <summary>Every manifest id.</summary>
    public IReadOnlyList<Guid> ManifestIds => [.. Projects.Select(p => p.ManifestId)];

    /// <summary>Every run id (05.2.2-T2's <c>GET /v1/projects/{p}/runs</c>).</summary>
    public IReadOnlyList<Guid> RunIds => [.. Projects.SelectMany(p => p.RunIds)];

    /// <summary>The member with <paramref name="label"/> (e.g. <c>viewer</c>, <c>tenant_admin</c>).</summary>
    public IsolationUser User(string label) => Users.Single(u => u.Label == label);
}

/// <summary>
/// The 02 §7 fixture set of the API isolation suite (02.9.1-T1.1): two orgs, <c>acme</c> and
/// <c>acme-2</c>, both displayed as <c>Acme</c>, with deliberately colliding project slugs
/// (<c>web</c>, <c>api</c>), suite slugs, case annotation ids/paths, member addresses and invite
/// address, all seeded through the public API as each org's <c>tenant_admin</c> wherever a
/// route exists.
/// </summary>
/// <remarks>
/// <para>Seeded per org, in order:</para>
/// <list type="bullet">
/// <item>org and projects — <c>POST /v1/orgs</c>, <c>POST /v1/orgs/{o}/projects</c> (the founder becomes <c>tenant_admin</c>);</item>
/// <item>active members — owner SQL (<c>membership</c> + <c>membership_role</c>, as
/// <c>tests/Identity.IntegrationTests/IdentityTestData.cs</c> does): an invite only becomes
/// active through 02.3.x's login, which is not merged, so no route can produce an active member;</item>
/// <item>a pending invite — <c>POST /v1/orgs/{o}/memberships</c>; org A additionally gets one invite address
/// org B never has (<c>invitee-a@example.test</c>, the platform-scope check's live org-A-only address, CR2);
/// an extra role grant — <c>POST …/memberships/{m}/roles</c>;</item>
/// <item>test cases — <c>ICaseIdentityService.RegisterDiscoveredAsync</c> in an <c>ITenantScope</c> (no POST route for
/// cases), synced twice with changed content so every case has two revisions;</item>
/// <item>suites + revisions, the <c>staging</c> environment revision (the environment row is created by the
/// revision route), a manifest, a run, two ingest tokens (one revoked), and a project-scoped producer JWT
/// from the exchange of the active ingest token.</item>
/// </list>
/// <para>
/// Role combinations: the member catalogue of <c>contracts/permissions.json</c> holds exactly five
/// built-in member roles (<c>viewer</c>, <c>qa_engineer</c>, <c>test_maintainer</c>,
/// <c>release_approver</c>, <c>tenant_admin</c>); each org has its founder (<c>tenant_admin</c> +
/// <c>release_approver</c>, granted by <c>POST /v1/orgs</c>) plus five members
/// (<see cref="MemberCombinations"/>), six users per org. The service roles (<c>ci_producer</c>,
/// <c>agent</c>) are token-only and the staff roles (<c>platform_operator</c>,
/// <c>billing_operator</c>) are never org members.
/// </para>
/// <para>Not buildable yet (see <see cref="NotYetBuildable"/>):</para>
/// <list type="bullet">
/// <item>one real session per user — 02.3.2 (sessions) is not merged; members are identified by
/// <see cref="IsolationApiFactory"/>'s header stand-in instead;</item>
/// <item>a custom role — <c>POST /v1/roles</c> is off by default (<c>EVIDGATE:Identity:CustomRolesEnabled</c>);
/// role-id routes use the built-in role ids.</item>
/// </list>
/// </remarks>
public sealed class IsolationWorld
{
    /// <summary>The environment key each project has one revision of.</summary>
    public const string EnvironmentKey = "staging";

    /// <summary>The colliding project slugs, in seeding order.</summary>
    public static IReadOnlyList<string> ProjectSlugs { get; } = ["web", "api"];

    /// <summary>The non-admin member role combinations seeded in each org (label → role codes).</summary>
    public static IReadOnlyList<(string Label, string[] Roles)> MemberCombinations { get; } =
    [
        ("viewer", ["viewer"]),
        ("qa_engineer", ["qa_engineer"]),
        ("test_maintainer", ["test_maintainer"]),
        ("release_approver", ["release_approver"]),
        ("qa_engineer+test_maintainer", ["qa_engineer", "test_maintainer"]),
    ];

    /// <summary>The 02 §7 fixture items this world cannot build yet, with the reason.</summary>
    public static IReadOnlyList<string> NotYetBuildable { get; } =
    [
        "one session per user: 02.3.2 (sessions) not merged; members use the header stand-in",
        "custom role: POST /v1/roles disabled by default (EVIDGATE:Identity:CustomRolesEnabled=false)",
    ];

    private const int CasesPerProject = 3;

    /// <summary>Two revisions per case, so <c>/v1/cases/{c}/revisions</c> pages at limit 1.</summary>
    private const int RevisionsPerCase = 2;

    /// <summary>Two waivers per project, so <c>/v1/projects/{p}/waivers</c> pages at limit 1 and the approve and revoke controls never share a row.</summary>
    private const int WaiversPerProject = 2;

    /// <summary>Two quarantine entries per project, so <c>/v1/projects/{p}/quarantine</c> pages at limit 1 and the remove control never shares a row.</summary>
    private const int QuarantinesPerProject = 2;

    /// <summary>Two runs per project, so <c>/v1/projects/{p}/runs</c> pages at limit 1 (05.2.2-T2), which is also what gives org A's first page a cursor for the cross-org step.</summary>
    private const int RunsPerProject = 2;

    /// <summary>The commit of the first tree; the second sync uses <see cref="SecondCommitSha"/>.</summary>
    private const string CommitSha = "bbbbbbb2222222";

    private const string SecondCommitSha = "ccccccc3333333";

    private IsolationWorld(IsolationOrg acme, IsolationOrg acme2, IReadOnlyDictionary<string, Guid> builtInRoleIds)
    {
        Acme = acme;
        Acme2 = acme2;
        BuiltInRoleIds = builtInRoleIds;
    }

    /// <summary>Org <c>acme</c> (org A).</summary>
    public IsolationOrg Acme { get; }

    /// <summary>Org <c>acme-2</c> (org B).</summary>
    public IsolationOrg Acme2 { get; }

    /// <summary>Both orgs, <see cref="Acme"/> first.</summary>
    public IReadOnlyList<IsolationOrg> Orgs => [Acme, Acme2];

    /// <summary>The built-in catalogue roles by code (shared by every org).</summary>
    public IReadOnlyDictionary<string, Guid> BuiltInRoleIds { get; }

    /// <summary>Always null: custom roles are disabled on the host, so no org-owned role exists.</summary>
    public static Guid? CustomRoleId => null;

    /// <summary>The other org of <paramref name="org"/>.</summary>
    public IsolationOrg Other(IsolationOrg org) => org == Acme ? Acme2 : Acme;

    /// <summary>Seeds both orgs through <paramref name="client"/> (the real host) and the owner connection.</summary>
    /// <param name="client">A client of the host under test.</param>
    /// <param name="services">The host's root service provider (case registration).</param>
    /// <param name="ownerConnectionString">The <c>evidgate_owner</c> connection (member rows and id lookups only).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task<IsolationWorld> SeedAsync(
        HttpClient client,
        IServiceProvider services,
        string ownerConnectionString,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(ownerConnectionString);

        var seeder = new Seeder(client, services, ownerConnectionString, cancellationToken);
        var roles = await seeder.BuiltInRolesAsync().ConfigureAwait(false);
        var acme = await seeder.SeedOrgAsync("acme", 1, roles).ConfigureAwait(false);
        var acme2 = await seeder.SeedOrgAsync("acme-2", 2, roles).ConfigureAwait(false);

        return new IsolationWorld(acme, acme2, roles);
    }

    /// <summary>Registers test cases through the public case-identity service; no route creates a case.</summary>
    internal static async Task RegisterFilesAsync(
        IServiceProvider services,
        Guid org,
        Guid project,
        string commitSha,
        IReadOnlyList<SourceFile> files,
        CancellationToken cancellationToken)
    {
        await using var scoped = services.CreateAsyncScope();
        await using var scope = await scoped.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(org, null, false, cancellationToken).ConfigureAwait(false);
        var outcome = await scoped.ServiceProvider.GetRequiredService<ICaseIdentityService>()
            .RegisterDiscoveredAsync(project, commitSha, files, cancellationToken).ConfigureAwait(false);
        if (!outcome.Succeeded)
        {
            throw new InvalidOperationException($"seed: case registration in project {project} failed: {outcome.Failure}");
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The seeding steps; every refused call fails the fixture with the route and the body.</summary>
    private sealed class Seeder(HttpClient client, IServiceProvider services, string ownerConnectionString, CancellationToken cancellationToken)
    {
        private const string DisplayName = "Acme";

        /// <summary>The subset of the seeded API tokens: reads the deny set allows.</summary>
        private static readonly string[] AutomationPermissions = ["run:read"];
        private static readonly string[] RetiredPermissions = ["run:read", "decision:read"];

        public async Task<IReadOnlyDictionary<string, Guid>> BuiltInRolesAsync()
        {
            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            await using var command = new NpgsqlCommand("select code, id from public.role where org_id is null", connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            var roles = new Dictionary<string, Guid>(StringComparer.Ordinal);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                roles[reader.GetString(0)] = reader.GetGuid(1);
            }

            return roles;
        }

        public async Task<IsolationOrg> SeedOrgAsync(string slug, int orgIndex, IReadOnlyDictionary<string, Guid> roles)
        {
            // Org + founder (tenant_admin) through the tenantless create route.
            var adminUser = Guid.CreateVersion7();
            var adminEmail = "admin@example.test";

            // 0044's `membership_user_fk` (membership.user_id -> public."user") makes the founder's
            // membership name a real account, so the row the login upsert would have written is seeded
            // first — the same owner seam as every other row of this world.
            await using (var connection = await OpenOwnerAsync().ConfigureAwait(false))
            await using (var insert = new NpgsqlCommand(
                """insert into public."user" (id, email) values (@id, @email) on conflict (id) do nothing""",
                connection))
            {
                insert.Parameters.AddWithValue("id", adminUser);
                insert.Parameters.AddWithValue("email", adminEmail);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var org = (await SendAsync(
                HttpMethod.Post, "/v1/orgs", adminUser, adminEmail, org: null, new { name = DisplayName, slug }, HttpStatusCode.Created).ConfigureAwait(false))
                .GetProperty("id").GetGuid();
            var (founderMembership, founderRoles) = await FounderMembershipAsync(org, adminUser).ConfigureAwait(false);
            var admin = new IsolationUser("tenant_admin", adminUser, adminEmail, founderMembership, founderRoles);

            var projects = new List<Guid>();
            foreach (var projectSlug in ProjectSlugs)
            {
                projects.Add((await SendAsync(
                    HttpMethod.Post, $"/v1/orgs/{org}/projects", admin, org, new { name = projectSlug, slug = projectSlug }, HttpStatusCode.Created).ConfigureAwait(false))
                    .GetProperty("id").GetGuid());
            }

            var members = new List<IsolationUser>();
            foreach (var (label, codes) in MemberCombinations)
            {
                members.Add(await SeedActiveMemberAsync(org, label, codes, roles).ConfigureAwait(false));
            }

            var inviteEmails = new List<string> { "invitee@example.test" };
            var invite = (await SendAsync(
                HttpMethod.Post,
                $"/v1/orgs/{org}/memberships",
                admin,
                org,
                new { email = inviteEmails[0], roles = new[] { roles["viewer"] } },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("id").GetGuid();

            // Org A only (orgIndex 1 = acme): one address no other org owns, so the platform-scope check
            // (02.9.1-T3.2 AC5) scans a live org-A-only address instead of an always-empty set (CR2). Seeded
            // through the same invite route as the shared invite above; org B never gets it.
            if (orgIndex == 1)
            {
                const string orgAOnlyInviteEmail = "invitee-a@example.test";
                await SendAsync(
                    HttpMethod.Post,
                    $"/v1/orgs/{org}/memberships",
                    admin,
                    org,
                    new { email = orgAOnlyInviteEmail, roles = new[] { roles["viewer"] } },
                    HttpStatusCode.Created).ConfigureAwait(false);
                inviteEmails.Add(orgAOnlyInviteEmail);
            }

            var approver = members.Single(m => m.Label == "release_approver");
            await SendAsync(
                HttpMethod.Post,
                $"/v1/orgs/{org}/memberships/{approver.MembershipId}/roles",
                admin,
                org,
                new { role_id = roles["viewer"] },
                HttpStatusCode.OK).ConfigureAwait(false);
            approver = approver with { RoleCodes = [.. approver.RoleCodes, "viewer"] };
            members[members.FindIndex(m => m.Label == "release_approver")] = approver;

            var maintainer = members.Single(m => m.Label == "test_maintainer");

            var seeded = new List<IsolationProject>();
            for (var i = 0; i < projects.Count; i++)
            {
                seeded.Add(await SeedProjectAsync(slug, org, projects[i], ProjectSlugs[i], admin, maintainer).ConfigureAwait(false));
            }

            await SeedSecurityEventsAsync(org, projects[0]).ConfigureAwait(false);
            await SeedHealingOptInsAsync(org, admin.UserId).ConfigureAwait(false);
            var supportGrants = await SeedSupportGrantsAsync(org).ConfigureAwait(false);
            var (agentPool, serviceIdentities) = await SeedServiceIdentitiesAsync(org, admin.MembershipId).ConfigureAwait(false);

            // Org A is the foreign side of every probe, so it is the self-made workspace (after its own seeding, so the
            // plan changes nothing about how it was built).
            if (orgIndex == 1)
            {
                await SelfMadeWorkspaceSeed.SeedAsync(ownerConnectionString, org, admin.UserId, cancellationToken)
                    .ConfigureAwait(false);
            }

            return new IsolationOrg
            {
                Id = org,
                Slug = slug,
                Admin = admin,
                Members = members,
                PendingInviteMembershipId = invite,
                InviteEmails = inviteEmails,
                ExtraGrant = new IsolationRoleGrant(approver.MembershipId, roles["viewer"]),
                Projects = seeded,
                SupportGrantIds = supportGrants,
                AgentPoolId = agentPool,
                ServiceIdentityIds = serviceIdentities,
                RoleIds = roles,
            };
        }

        /// <summary>
        /// The org's three support grants (02.8.1 §5): two filed as <c>requested</c> and one whose expiry has passed. The tenant's request route is the
        /// operator's and is not mapped in this host, so no route of this world can file one and only the owner seam
        /// can. Three rows, and three distinct operator accounts, so the approve and revoke probes never touch one row —
        /// the suite's world is shared by every test in the collection, and a mutated grant would change what a later
        /// test reads. The operator accounts are <c>public.platform_operator</c> rows (0158's FK), with no tenant
        /// membership, which is what an operator account is.
        /// </summary>
        /// <param name="org">The tenant the grants open.</param>
        private async Task<IReadOnlyList<Guid>> SeedSupportGrantsAsync(Guid org)
        {
            var grants = new List<Guid>();

            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            foreach (var (reason, expired) in new[]
                     {
                         ("isolation probe: approve", false),
                         ("isolation probe: revoke", false),
                         ("isolation probe: expired", true),
                     })
            {
                var operatorUser = Guid.CreateVersion7();
                var grant = Guid.CreateVersion7();

                await using var insert = new NpgsqlCommand(
                    """
                    insert into public.platform_operator (id, issuer, subject)
                    values (@operator, 'https://accounts.google.com', @operator::text);
                    insert into public.support_grant
                        (id, org_id, operator_user_id, scopes, project_ids, reason, expires_at, created_at)
                    values
                        (@id, @org_id, @operator, array['run:read'], '{}'::uuid[], @reason,
                         now() + @expires_in::interval, now() - @age::interval)
                    """,
                    connection);

                insert.Parameters.AddWithValue("operator", operatorUser);
                insert.Parameters.AddWithValue("id", grant);
                insert.Parameters.AddWithValue("org_id", org);
                insert.Parameters.AddWithValue("reason", reason);
                // An expired grant is filed four hours ago and lapsed one hour ago: inside the 72 h expiry window.
                insert.Parameters.AddWithValue("expires_in", expired ? "-1 hour" : "2 hours");
                insert.Parameters.AddWithValue("age", expired ? "4 hours" : "0 seconds");
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                grants.Add(grant);
            }

            return grants;
        }

        /// <summary>One agent pool and two of its service identities, seeded as the owner: no route can create an identity without answering its private key once.</summary>
        private async Task<(Guid PoolId, IReadOnlyList<Guid> Identities)> SeedServiceIdentitiesAsync(Guid org, Guid createdBy)
        {
            var pool = Guid.CreateVersion7();
            var identities = new List<Guid>();

            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            await using (var insert = new NpgsqlCommand(
                "insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability) values (@id, @org, 'isolation-pool', 1, '{}'::jsonb)",
                connection))
            {
                insert.Parameters.AddWithValue("id", pool);
                insert.Parameters.AddWithValue("org", org);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var name in new[] { "isolation-probe-one", "isolation-probe-two" })
            {
                var id = Guid.CreateVersion7();
                await using var insert = new NpgsqlCommand(
                    """
                    insert into public.service_identity
                        (id, org_id, pool_id, name, public_key, expires_at, created_at, created_by)
                    values (@id, @org, @pool, @name, @public_key, now() + interval '30 days', now(), @created_by)
                    """,
                    connection);
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("org", org);
                insert.Parameters.AddWithValue("pool", pool);
                insert.Parameters.AddWithValue("name", name);
                insert.Parameters.AddWithValue("public_key", new byte[91]);
                insert.Parameters.AddWithValue("created_by", createdBy);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                identities.Add(id);
            }

            return (pool, identities);
        }

        /// <summary>Two pending AI opt-in requests, so the list walk at <c>limit=1</c> has a cursor to carry across orgs.</summary>
        private async Task SeedHealingOptInsAsync(Guid org, Guid requestedBy)
        {
            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (var scope = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
            {
                scope.Parameters.AddWithValue("org", org.ToString("D", CultureInfo.InvariantCulture));
                await scope.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var provider in new[] { "isolation-probe-one", "isolation-probe-two" })
            {
                await using var insert = new NpgsqlCommand(
                    """
                    insert into public.healing_optin (id, org_id, provider, scope, requested_by, requested_expires_at)
                    values (@id, @org_id, @provider, '{"all": true}'::jsonb, @requested_by, now() + interval '30 days')
                    """,
                    connection,
                    transaction);
                insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
                insert.Parameters.AddWithValue("org_id", org);
                insert.Parameters.AddWithValue("provider", provider);
                insert.Parameters.AddWithValue("requested_by", requestedBy);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Three security events of the org (11.5.1-T5): no emitter module writes the table yet, so the world seeds
        /// what the read serves. Three rows make the isolation walk page at <c>limit=1</c> and leave org A's first
        /// page a <c>next_cursor</c> for the cross-org cursor step. Seeded through the owner connection inside a
        /// tenant scope, because the table is under FORCE row level security and only its own org may see the rows.
        /// </summary>
        /// <param name="org">The org (and the tenant scope) the rows belong to.</param>
        /// <param name="project">The project of the first row; the others belong to no project.</param>
        private async Task SeedSecurityEventsAsync(Guid org, Guid project)
        {
            string[] types = ["auth_failure", "cross_tenant_probe", "support_access"];

            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (var scope = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
            {
                scope.Parameters.AddWithValue("org", org.ToString("D", CultureInfo.InvariantCulture));
                await scope.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }

            for (var index = 0; index < types.Length; index++)
            {
                await using var insert = new NpgsqlCommand(
                    """
                    insert into public.security_event
                        (id, org_id, project_id, type, severity, actor, details, created_at)
                    values
                        (@id, @org_id, @project_id, @type, 'info', '{"kind":"system"}'::jsonb, '{"count":1}'::jsonb,
                         now() - make_interval(secs => @offset))
                    """,
                    connection,
                    transaction);

                insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
                insert.Parameters.AddWithValue("org_id", org);
                insert.Parameters.AddWithValue("project_id", index == 0 ? project : (object)DBNull.Value);
                insert.Parameters.AddWithValue("type", types[index]);
                insert.Parameters.AddWithValue("offset", index);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<IsolationProject> SeedProjectAsync(string orgSlug, Guid org, Guid project, string projectSlug, IsolationUser admin, IsolationUser maintainer)
        {
            var (cases, caseRevisions) = await SeedCasesAsync(org, project).ConfigureAwait(false);
            var primaryRevisions = caseRevisions.Select(revisions => revisions[0]).ToArray();

            var suites = new List<Guid>();
            var suiteRevisions = new List<Guid>();
            foreach (var (suiteSlug, members) in new[] { ("smoke", primaryRevisions), ("regression", primaryRevisions.Take(2).ToArray()) })
            {
                var suite = (await SendAsync(
                    HttpMethod.Post, $"/v1/projects/{project}/suites", admin, org, new { name = suiteSlug, slug = suiteSlug }, HttpStatusCode.Created).ConfigureAwait(false))
                    .GetProperty("id").GetGuid();
                var revision = (await SendAsync(
                    HttpMethod.Post,
                    $"/v1/suites/{suite}/revisions",
                    admin,
                    org,
                    new { members = members.Select(id => new { case_revision_id = id }).ToArray() },
                    HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("suite_revision_id").GetGuid();
                suites.Add(suite);
                suiteRevisions.Add(revision);
            }

            // Fixtures are seeded through the API like every other catalog object, so the create path is exercised by the
            // isolation suite as well as by its own tests.
            var fixtures = new List<Guid>();
            foreach (var fixtureKey in new[] { "users", "orders" })
            {
                fixtures.Add((await SendAsync(
                    HttpMethod.Post,
                    $"/v1/projects/{project}/fixtures",
                    admin,
                    org,
                    new { fixture_key = fixtureKey, seed_version = "v1", body_ref = $"seeds/{fixtureKey}.json" },
                    HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("fixture_id").GetGuid());
            }

            var environmentRevision = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/environments/{EnvironmentKey}/revisions",
                admin,
                org,
                new
                {
                    base_urls = new Dictionary<string, string>(StringComparer.Ordinal) { ["web"] = $"https://{projectSlug}.{orgSlug}.example.test" },
                    dependency_versions = new Dictionary<string, string>(StringComparer.Ordinal) { ["postgres"] = "18.0" },
                },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("revision_id").GetGuid();

            var policyRevision = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/policies",
                admin,
                org,
                new { flaky_budget = 0 },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("id").GetGuid();

            var manifest = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/manifests",
                admin,
                org,
                Manifest(suiteRevisions[0], primaryRevisions, environmentRevision),
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("manifest_id").GetGuid();

            // 05.3.1-T1 + 05.2.2-T2: two runs of that manifest, so GET /v1/runs/{r} has a real org-A run id to
            // probe with (the route is addressed by run id alone; a random id would not prove RLS hides a real
            // row) AND GET /v1/projects/{p}/runs pages at limit 1. The first body carries a branch/main `ref`,
            // which the ?ref_name=main filter matches — so a cross-tenant leak of the filter path would surface a
            // real org-A row instead of an empty page.
            var runs = new List<Guid>();
            for (var i = 0; i < RunsPerProject; i++)
            {
                runs.Add((await SendAsync(
                    HttpMethod.Post,
                    $"/v1/projects/{project}/runs",
                    admin,
                    org,
                    i == 0
                        ? new { manifest_id = manifest, @ref = new { kind = "branch", name = "main" } }
                        : new { manifest_id = manifest },
                    HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("run_id").GetGuid());
            }

            // Active releases through the route, so the isolation probes address a real row by id instead of
            // writing an org-A release of their own while a snapshot is being compared.
            var releases = await SeedReleasesAsync(project, org, admin, environmentRevision).ConfigureAwait(false);

            var waivers = new List<Guid>();
            for (var i = 0; i < WaiversPerProject; i++)
            {
                waivers.Add((await SendAsync(
                    HttpMethod.Post,
                    "/v1/waivers",
                    admin,
                    org,
                    new
                    {
                        project_id = project,
                        scope = "case",
                        target_id = cases[i % cases.Length],
                        reason = $"isolation waiver {i}",
                        expires_at = DateTimeOffset.UtcNow.AddDays(30),
                    },
                    HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("id").GetGuid());
            }

            // Quarantine writes need `quarantine:write`, held by `test_maintainer` only (D1), so the maintainer
            // seeds them; the project's active policy revision carries no critical cases, so every case is allowed.
            var quarantines = new List<Guid>();
            for (var i = 0; i < QuarantinesPerProject; i++)
            {
                quarantines.Add((await SendAsync(
                    HttpMethod.Post,
                    "/v1/quarantine",
                    maintainer,
                    org,
                    new
                    {
                        project_id = project,
                        case_id = cases[i % cases.Length],
                        owner = maintainer.MembershipId,
                        reason = $"isolation quarantine {i}",
                        expires_at = DateTimeOffset.UtcNow.AddDays(30),
                    },
                    HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("id").GetGuid());
            }

            var active = await SendAsync(
                HttpMethod.Post, $"/v1/projects/{project}/ingest-tokens", admin, org, new { name = "active" }, HttpStatusCode.Created).ConfigureAwait(false);
            var revokedToken = await SendAsync(
                HttpMethod.Post, $"/v1/projects/{project}/ingest-tokens", admin, org, new { name = "revoked" }, HttpStatusCode.Created).ConfigureAwait(false);
            var revoked = revokedToken.GetProperty("token").GetProperty("id").GetGuid();
            await SendAsync(HttpMethod.Delete, $"/v1/ingest-tokens/{revoked}", admin, org, body: null, HttpStatusCode.NoContent).ConfigureAwait(false);

            var apiToken = await SendAsync(
                HttpMethod.Post, $"/v1/projects/{project}/api-tokens", admin, org,
                new { name = "automation", permissions = AutomationPermissions, expires_at = DateTimeOffset.UtcNow.AddDays(60) },
                HttpStatusCode.OK).ConfigureAwait(false);
            var revokedApiToken = await SendAsync(
                HttpMethod.Post, $"/v1/projects/{project}/api-tokens", admin, org,
                new { name = "retired", permissions = RetiredPermissions, expires_at = DateTimeOffset.UtcNow.AddDays(60) },
                HttpStatusCode.OK).ConfigureAwait(false);
            var revokedApiTokenId = revokedApiToken.GetProperty("id").GetGuid();
            await SendAsync(HttpMethod.Delete, $"/v1/api-tokens/{revokedApiTokenId}", admin, org, body: null, HttpStatusCode.NoContent).ConfigureAwait(false);

            // Registration does not contact a literal address; the real endpoint id makes a foreign 404 meaningful.
            var webhookEndpoint = await SendAsync(
                HttpMethod.Post, $"/v1/projects/{project}/webhook-endpoints", admin, org,
                new { url = "https://93.184.216.34/isolation" }, HttpStatusCode.Created).ConfigureAwait(false);

            var secret = active.GetProperty("secret").GetString()
                ?? throw new InvalidOperationException($"seed: ingest token of project {project} returned no secret");
            var exchanged = await SendAsync(
                HttpMethod.Post, "/v1/ci/token", user: null, email: null, org: null, new { ingest_token = secret }, HttpStatusCode.OK).ConfigureAwait(false);
            if (exchanged.GetProperty("project_id").GetGuid() != project)
            {
                throw new InvalidOperationException($"seed: the ci_producer token of project {project} names another project");
            }

            // The feature tree, one checklist item and one manual test case (13.1.1-T2), created through the
            // routes themselves so the isolation cases address the ids a real caller would hold.
            var authoringNodes = new List<Guid>();
            var authoringRoot = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/nodes",
                admin,
                org,
                new { kind = "module", title = "isolation module" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("node_id").GetGuid();
            authoringNodes.Add(authoringRoot);
            var authoringFeature = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/nodes",
                admin,
                org,
                new { parent_id = authoringRoot, kind = "feature", title = "isolation feature" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("node_id").GetGuid();
            authoringNodes.Add(authoringFeature);
            // Items attach only to a `category`/`sub_category` node (13.1.1 AC1/AC3), so the item hangs off the
            // third level, never off the `feature`.
            authoringNodes.Add((await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/nodes",
                admin,
                org,
                new { parent_id = authoringFeature, kind = "category", title = "isolation category" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("node_id").GetGuid());
            var authoringItem = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/checklist-items",
                admin,
                org,
                new { node_id = authoringNodes[2], title = "isolation item", priority = "high" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("item_id").GetGuid();
            var authoringCase = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/manual-cases",
                admin,
                org,
                new
                {
                    checklist_item_id = authoringItem,
                    title = "isolation case",
                    steps = new[] { new { no = 1, action = "open", expected = "shown" } },
                    priority = "high",
                },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("case_id").GetGuid();

            // A second row on each list route, so the three authoring lists page at limit 1 and the cross-org cursor
            // step of the full-pagination case runs (a one-row list has no next_cursor).
            var authoringSecondRoot = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/nodes",
                admin,
                org,
                new { kind = "module", title = "isolation module 2" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("node_id").GetGuid();
            var authoringSecondItem = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/checklist-items",
                admin,
                org,
                new { node_id = authoringNodes[2], title = "isolation item 2", priority = "high" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("item_id").GetGuid();
            var authoringSecondCase = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/manual-cases",
                admin,
                org,
                new
                {
                    checklist_item_id = authoringItem,
                    title = "isolation case 2",
                    steps = new[] { new { no = 1, action = "open", expected = "shown" } },
                    priority = "high",
                },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("case_id").GetGuid();

            // Two requirements per project, so the requirement list pages at limit 1 and its object routes name a real row
            // of the victim tenant rather than a random id alone.
            var authoringRequirementCreated = await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/requirements",
                admin,
                org,
                new { kind = "user_story", title = "isolation requirement", body = "the first body" },
                HttpStatusCode.Created).ConfigureAwait(false);
            var authoringRequirement = authoringRequirementCreated.GetProperty("requirement_id").GetGuid();
            var authoringRequirementVersion = authoringRequirementCreated.GetProperty("version_id").GetGuid();
            var authoringSecondRequirement = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/requirements",
                admin,
                org,
                new { kind = "epic", title = "isolation requirement 2" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("requirement_id").GetGuid();

            // Two persisted links on the requirement, so the unlink route's probes name a real link of the victim
            // tenant instead of a random id that 404s whatever the lookup does. The second link is the one org B's
            // own control deletes, which keeps the first one intact for every foreign probe that follows.
            var authoringRequirementLink = await LinkRequirementAsync(admin, org, project, authoringRequirement, authoringRequirementVersion, authoringItem)
                .ConfigureAwait(false);
            var authoringRequirementDisposableLink = await LinkRequirementAsync(admin, org, project, authoringRequirement, authoringRequirementVersion, authoringSecondItem)
                .ConfigureAwait(false);

            // 13.1.1-T3: the version timeline (routes 22/23) and one tombstone per entity restore route (6, 11, 18).
            // Every row is produced through a route, and each tombstone's version is read back through route 22 instead
            // of being assumed: the delete routes answer 204 without a body, and the timeline is where a caller learns
            // the tag `If-Match` must present (AC19). A soft-deleted row still counts in neither list (the walks above
            // expect exactly the two live rows), and the node is a leaf under the `category`, so nothing else moves.
            var authoringRestorableNode = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/nodes",
                admin,
                org,
                new { parent_id = authoringNodes[2], kind = "sub_category", title = "isolation restorable node" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("node_id").GetGuid();
            await SendIfMatchAsync(
                HttpMethod.Delete,
                $"/v1/projects/{project}/authoring/nodes/{authoringRestorableNode}",
                admin,
                org,
                "\"1\"",
                HttpStatusCode.NoContent).ConfigureAwait(false);
            var authoringRestorableNodeVersion = await DeletedVersionAsync(project, "feature_node", authoringRestorableNode, admin, org).ConfigureAwait(false);

            var authoringRestorableItem = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/checklist-items",
                admin,
                org,
                new { node_id = authoringNodes[2], title = "isolation restorable item", priority = "high" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("item_id").GetGuid();
            await SendIfMatchAsync(
                HttpMethod.Delete,
                $"/v1/projects/{project}/authoring/checklist-items/{authoringRestorableItem}",
                admin,
                org,
                "\"1\"",
                HttpStatusCode.NoContent).ConfigureAwait(false);
            var authoringRestorableItemVersion = await DeletedVersionAsync(project, "checklist_item", authoringRestorableItem, admin, org).ConfigureAwait(false);

            var authoringRestorableCase = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/manual-cases",
                admin,
                org,
                new
                {
                    checklist_item_id = authoringSecondItem,
                    title = "isolation restorable case",
                    steps = new[] { new { no = 1, action = "open", expected = "shown" } },
                    priority = "high",
                },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("case_id").GetGuid();
            await SendIfMatchAsync(
                HttpMethod.Delete,
                $"/v1/projects/{project}/authoring/manual-cases/{authoringRestorableCase}",
                admin,
                org,
                "\"1\"",
                HttpStatusCode.NoContent).ConfigureAwait(false);
            var authoringRestorableCaseVersion = await DeletedVersionAsync(project, "manual_test_case", authoringRestorableCase, admin, org).ConfigureAwait(false);

            var authoringVersion = (await SendAsync(
                HttpMethod.Get,
                $"/v1/projects/{project}/authoring/versions?limit=1",
                admin,
                org,
                body: null,
                HttpStatusCode.OK).ConfigureAwait(false)).GetProperty("items")[0].GetProperty("version_id").GetGuid();

            // Seeded after the version read above: the restore control replays that newest version and drafts a case.
            var (manualRuns, manualRunCases, manualRunCase) = await SeedManualRunsAsync(project, org, admin, authoringItem).ConfigureAwait(false);
            var (scriptRegistration, generatedScripts, approvableScript, approvableHash, approvedScript) = await GeneratedScriptSeed.SeedAsync(
                (url, body, expected) => SendAsync(HttpMethod.Post, url, admin, org, body, expected),
                (script, hash) => SendCoreAsync(
                    HttpMethod.Post,
                    $"/v1/projects/{project}/generated-scripts/{script:D}/approve",
                    admin.UserId,
                    admin.Email,
                    org,
                    new { content_hash = hash },
                    "\"1\"",
                    HttpStatusCode.Created),
                org,
                project,
                manualRunCase).ConfigureAwait(false);

            // One queued comment per project, through the queue route like every other row here. The change
            // routes' isolation probes name it, so a scope that forgot the project would answer with this row
            // instead of the random-id control's 404.
            var authoringChange = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/changes",
                admin,
                org,
                new
                {
                    target_kind = "checklist_item",
                    target_id = authoringItem,
                    change_type = "comment",
                    payload = new { body = "isolation queued change" },
                    reason = "isolation seed",
                },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("change_id").GetGuid();

            // One text intake per project through the intake route: the intake read's isolation probes name it, so a
            // scope that forgot the project would answer with this row instead of the random-id control's 404.
            var authoringIntake = (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/intakes",
                admin,
                org,
                new { kind = "text", feature_node_id = authoringFeature, text = "isolation requirement text" },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("intake_id").GetGuid();

            // One run-less requirement-input artifact per project, inserted by the owner connection: the input
            // read's and complete's isolation probes name a real row of the victim tenant, and the ready state lets
            // the caller's own complete answer the stored outcome without object storage.
            var authoringInputArtifact = await SeedInputArtifactAsync(org, project, admin.UserId).ConfigureAwait(false);
            var manualEvidenceArtifact = await SeedManualEvidenceArtifactAsync(
                org, project, admin.UserId, manualRuns[0], manualRunCases[0]).ConfigureAwait(false);
            var scriptFileArtifact = await SeedScriptFileArtifactAsync(
                org, project, admin.UserId, generatedScripts[0]).ConfigureAwait(false);

            // One queued generation per project, inserted by the owner connection: the generation detail, cancel and
            // accept probes name a real row of the victim tenant, and the list walk pages it.
            var authoringGeneration = await GenerationReadSeed.SeedAsync(ownerConnectionString, org, project, authoringIntake, cancellationToken)
                .ConfigureAwait(false);

            // Two drafts per project through the create route (03.6.1), so the project list pages at limit 1 and the
            // un-nested object routes name a real row of the victim tenant rather than a random id alone.
            var drafts = new List<Guid>();
            foreach (var draftPath in new[] { "tests/isolation-a.ts", "tests/isolation-b.ts" })
            {
                var draft = await SendAsync(
                    HttpMethod.Post,
                    $"/v1/projects/{project}/drafts",
                    admin,
                    org,
                    new
                    {
                        kind = "template",
                        base_commit = "abcdef1",
                        content = new
                        {
                            files = new[]
                            {
                                new
                                {
                                    path = draftPath,
                                    body_sha = "sha256:" + new string('a', 64),
                                    body_ref = "drafts/isolation.ts",
                                },
                            },
                        },
                    },
                    HttpStatusCode.Created).ConfigureAwait(false);
                drafts.Add(draft.GetProperty("id").GetGuid());
            }

            var (reportId, reportJobId, reportShareId, reportDisposableShareId) = await ReportReadSeed.SeedAsync(ownerConnectionString, org, project, authoringRequirement, cancellationToken)
                .ConfigureAwait(false);
            var roleProfileId = await RoleProfileReadSeed.SeedAsync(ownerConnectionString, org, project, admin.MembershipId, cancellationToken)
                .ConfigureAwait(false);
            var incidentIds = await IncidentReadSeed.SeedAsync(ownerConnectionString, org, project, runs[1], cancellationToken)
                .ConfigureAwait(false);
            var candidateIds = await CandidateReadSeed.SeedAsync(ownerConnectionString, org, project, incidentIds[0], approvedScript, cancellationToken)
                .ConfigureAwait(false);

            return new IsolationProject
            {
                Id = project,
                Slug = projectSlug,
                ActiveTokenId = active.GetProperty("token").GetProperty("id").GetGuid(),
                ActiveTokenSecret = secret,
                RevokedTokenId = revoked,
                RevokedTokenSecret = revokedToken.GetProperty("secret").GetString()
                    ?? throw new InvalidOperationException($"seed: revoked ingest token of project {project} returned no secret"),
                ApiTokenIds = [apiToken.GetProperty("id").GetGuid(), revokedApiTokenId],
                WebhookEndpointId = webhookEndpoint.GetProperty("id").GetGuid(),
                CiProducerJwt = exchanged.GetProperty("token").GetString()
                    ?? throw new InvalidOperationException($"seed: the ci/token exchange of project {project} returned no token"),
                CaseIds = cases,
                CaseRevisionIds = primaryRevisions,
                CaseRevisions = [.. caseRevisions.Select(perCase => (IReadOnlyList<Guid>)perCase)],
                SuiteIds = suites,
                SuiteRevisionIds = suiteRevisions,
                FixtureIds = fixtures,
                EnvironmentRevisionId = environmentRevision,
                PolicyRevisionId = policyRevision,
                ManifestId = manifest,
                ReleaseId = releases[0],
                ReleaseIds = releases,
                RunIds = runs,
                CaseImportIds = await CaseImportReadSeed.SeedAsync(ownerConnectionString, org, project, cancellationToken).ConfigureAwait(false),
                IncidentIds = incidentIds,
                CandidateIds = candidateIds,
                WaiverIds = waivers,
                QuarantineIds = quarantines,
                AuthoringNodeIds = authoringNodes,
                AuthoringItemId = authoringItem,
                AuthoringManualCaseId = authoringCase,
                AuthoringSecondRootNodeId = authoringSecondRoot,
                AuthoringSecondItemId = authoringSecondItem,
                AuthoringSecondManualCaseId = authoringSecondCase,
                AuthoringRequirementId = authoringRequirement,
                AuthoringRequirementVersionId = authoringRequirementVersion,
                AuthoringSecondRequirementId = authoringSecondRequirement,
                AuthoringRequirementLinkId = authoringRequirementLink,
                AuthoringRequirementDisposableLinkId = authoringRequirementDisposableLink,
                AuthoringVersionId = authoringVersion,
                AuthoringChangeId = authoringChange,
                AuthoringIntakeId = authoringIntake,
                AuthoringInputArtifactId = authoringInputArtifact,
                AuthoringGenerationId = authoringGeneration,
                DraftIds = drafts,
                ManualRunIds = manualRuns,
                ManualRunCaseIds = manualRunCases,
                ManualRunApprovedCaseId = manualRunCase,
                ManualEvidenceArtifactId = manualEvidenceArtifact,
                ScriptRegistration = scriptRegistration,
                GeneratedScriptIds = generatedScripts,
                ScriptFileArtifactId = scriptFileArtifact,
                ApprovableScriptId = approvableScript,
                ApprovableContentHash = approvableHash,
                ApprovedScriptId = approvedScript,
                ReportId = reportId,
                ReportJobId = reportJobId,
                ReportShareId = reportShareId,
                ReportDisposableShareId = reportDisposableShareId,
                RoleProfileId = roleProfileId,
                AuthoringDeletedNodeId = authoringRestorableNode,
                AuthoringDeletedNodeVersion = authoringRestorableNodeVersion,
                AuthoringDeletedItemId = authoringRestorableItem,
                AuthoringDeletedItemVersion = authoringRestorableItemVersion,
                AuthoringDeletedManualCaseId = authoringRestorableCase,
                AuthoringDeletedManualCaseVersion = authoringRestorableCaseVersion,
            };
        }

        /// <summary>
        /// Two open manual runs through the create route, over a dedicated case approved through the state route (only
        /// an approved case is pinned), so the list pages at limit 1 and the run routes' cross-tenant probes name a
        /// real run and a real pinned case, and the approved case is the create probes' live selection.
        /// </summary>
        private async Task<(IReadOnlyList<Guid> RunIds, IReadOnlyList<Guid> RunCaseIds, Guid ApprovedCase)> SeedManualRunsAsync(
            Guid project,
            Guid org,
            IsolationUser admin,
            Guid item)
        {
            var created = await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/manual-cases",
                admin,
                org,
                new
                {
                    checklist_item_id = item,
                    title = "isolation run case",
                    steps = new[] { new { no = 1, action = "open", expected = "shown" } },
                    priority = "high",
                },
                HttpStatusCode.Created).ConfigureAwait(false);
            var caseId = created.GetProperty("case_id").GetGuid();
            var tag = string.Create(CultureInfo.InvariantCulture, $"\"{created.GetProperty("version").GetInt32()}\"");
            await SendCoreAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/manual-cases/{caseId}/state",
                admin.UserId,
                admin.Email,
                org,
                new { state = "approved" },
                tag,
                HttpStatusCode.OK).ConfigureAwait(false);

            List<Guid> runs = [];
            List<Guid> runCases = [];
            foreach (var label in new[] { "isolation run 1", "isolation run 2" })
            {
                var run = await SendAsync(
                    HttpMethod.Post,
                    $"/v1/projects/{project}/manual-runs",
                    admin,
                    org,
                    new { name = label, build_label = "isolation-build", selection = new { case_ids = new[] { caseId } } },
                    HttpStatusCode.Created).ConfigureAwait(false);
                runs.Add(run.GetProperty("run_id").GetGuid());
                runCases.Add(run.GetProperty("cases")[0].GetProperty("run_case_id").GetGuid());
            }

            return (runs, runCases, caseId);
        }

        /// <summary>
        /// Two active releases of <paramref name="environmentRevision"/> through <c>POST /v1/projects/{p}/releases</c>:
        /// one <c>web</c> component at a fixed digest each, so a cross-tenant read or bind names a real row and the
        /// release list pages at limit 1.
        /// </summary>
        private async Task<IReadOnlyList<Guid>> SeedReleasesAsync(Guid project, Guid org, IsolationUser admin, Guid environmentRevision)
        {
            var ids = new List<Guid>();
            foreach (var name in new[] { "isolation seed release", "isolation seed release 2" })
            {
                var created = await SendAsync(
                    HttpMethod.Post,
                    $"/v1/projects/{project}/releases",
                    admin,
                    org,
                    new
                    {
                        name,
                        state = "active",
                        components = new[]
                        {
                            new { component_key = "web", digest = "sha256:" + new string('a', 64), environment_revision_id = environmentRevision },
                        },
                    },
                    HttpStatusCode.Created).ConfigureAwait(false);

                ids.Add(created.GetProperty("release_id").GetGuid());
            }

            return ids;
        }

        /// <summary>
        /// Registers <see cref="CasesPerProject"/> cases through the public case-identity service, as
        /// <c>ManifestTests.SeedCasesAsync</c> does, then syncs the same tree once more with changed content so every
        /// case has <see cref="RevisionsPerCase"/> revisions (the list route pages at limit 1). Paths and annotation
        /// ids are the same in every project of both orgs on purpose (they are unique per org and project only).
        /// </summary>
        private async Task<(Guid[] Cases, Guid[][] Revisions)> SeedCasesAsync(Guid org, Guid project)
        {
            await RegisterTreeAsync(org, project, CommitSha, salt: 0).ConfigureAwait(false);
            await RegisterTreeAsync(org, project, SecondCommitSha, salt: 1).ConfigureAwait(false);

            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                """
                select c.id, r.id
                  from public.test_case c
                  join public.test_revision r on r.org_id = c.org_id and r.case_id = c.id
                 where c.org_id = @org and c.project_id = @project
                 order by c.file_path, r.created_at, r.id
                """,
                connection);
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("project", project);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            var cases = new List<Guid>();
            var revisions = new List<List<Guid>>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var caseId = reader.GetGuid(0);
                if (cases.Count == 0 || cases[^1] != caseId)
                {
                    cases.Add(caseId);
                    revisions.Add([]);
                }

                revisions[^1].Add(reader.GetGuid(1));
            }

            if (cases.Count != CasesPerProject || revisions.Any(perCase => perCase.Count != RevisionsPerCase))
            {
                throw new InvalidOperationException(
                    $"seed: project {project} has {cases.Count} case(s) with revisions [{string.Join(", ", revisions.Select(r => r.Count))}], expected {CasesPerProject} cases of {RevisionsPerCase}");
            }

            return ([.. cases], [.. revisions.Select(perCase => perCase.ToArray())]);
        }

        /// <summary>
        /// One case-identity sync of the project's tree; <paramref name="salt"/> changes the file content so the
        /// second sync appends a revision instead of hitting the <c>(org_id, case_id, revision_hash)</c> key.
        /// </summary>
        private async Task RegisterTreeAsync(Guid org, Guid project, string commitSha, int salt)
        {
            var files = Enumerable.Range(0, CasesPerProject).Select(i => new SourceFile(
                string.Create(CultureInfo.InvariantCulture, $"iso/{i}.spec.ts"),
                string.Create(CultureInfo.InvariantCulture, $"// evidgate.id: 018f2f0e-8a52-7c4b-9d3e-{i:D12}\ntest('{i}', () => {{ expect(a).toBe({i + salt}); }});"),
                "playwright",
                "typescript")).ToArray();

            await RegisterFilesAsync(services, org, project, commitSha, files, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// An active member with <paramref name="codes"/> through the owner seam (the shape of
        /// <c>IdentityTestData.SeedActiveMemberAsync</c>): no route activates a membership before 02.3.x.
        /// </summary>
        private async Task<IsolationUser> SeedActiveMemberAsync(Guid org, string label, string[] codes, IReadOnlyDictionary<string, Guid> roles)
        {
            var user = Guid.CreateVersion7();
            var membership = Guid.CreateVersion7();
            var email = $"{label.Replace('+', '-')}@example.test";

            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (var insert = new NpgsqlCommand(
                """insert into public."user" (id, email) values (@id, @email)""",
                connection,
                transaction))
            {
                insert.Parameters.AddWithValue("id", user);
                insert.Parameters.AddWithValue("email", email);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var insert = new NpgsqlCommand(
                """
                insert into public.membership (id, org_id, user_id, invited_email, status, created_at, updated_at, version)
                values (@id, @org_id, @user_id, @email, 'active', now(), now(), 1)
                """,
                connection,
                transaction))
            {
                insert.Parameters.AddWithValue("id", membership);
                insert.Parameters.AddWithValue("org_id", org);
                insert.Parameters.AddWithValue("user_id", user);
                insert.Parameters.AddWithValue("email", email);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var code in codes)
            {
                await using var grant = new NpgsqlCommand(
                    """
                    insert into public.membership_role (id, org_id, membership_id, role_id, granted_at, created_at, updated_at, version)
                    values (@id, @org_id, @membership_id, @role_id, now(), now(), now(), 1)
                    """,
                    connection,
                    transaction);
                grant.Parameters.AddWithValue("id", Guid.CreateVersion7());
                grant.Parameters.AddWithValue("org_id", org);
                grant.Parameters.AddWithValue("membership_id", membership);
                grant.Parameters.AddWithValue("role_id", roles[code]);
                await grant.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return new IsolationUser(label, user, email, membership, codes);
        }

        /// <summary>The founder's membership and its role codes (the create route grants <c>tenant_admin</c> and <c>release_approver</c>).</summary>
        private async Task<(Guid Membership, IReadOnlyList<string> Roles)> FounderMembershipAsync(Guid org, Guid user)
        {
            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                """
                select m.id, r.code
                  from public.membership m
                  join public.membership_role mr on mr.org_id = m.org_id and mr.membership_id = m.id
                  join public.role r on r.id = mr.role_id
                 where m.org_id = @org and m.user_id = @user and m.status = 'active'
                 order by r.code
                """,
                connection);
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("user", user);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            Guid? membership = null;
            var roles = new List<string>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                membership = reader.GetGuid(0);
                roles.Add(reader.GetString(1));
            }

            if (membership is not { } id || !roles.Contains("tenant_admin"))
            {
                throw new InvalidOperationException($"seed: org {org} has no active tenant_admin founder membership for {user}");
            }

            return (id, roles);
        }

        /// <summary>A 05.1.1 manifest over the suite revision, one variant, the seeded environment (shape of <c>ManifestUnitTests.Build</c>).</summary>
        private static JsonObject Manifest(Guid suiteRevision, Guid[] caseRevisions, Guid environmentRevision)
        {
            var planned = new JsonArray();
            foreach (var caseRevision in caseRevisions)
            {
                planned.Add(new JsonObject
                {
                    ["case_revision_id"] = caseRevision.ToString(),
                    ["variant"] = new JsonObject { ["params"] = new JsonObject { ["browser"] = "chromium" } },
                    ["target_env"] = EnvironmentKey,
                });
            }

            return new JsonObject
            {
                ["schema_version"] = 1,
                ["suite_revision_id"] = suiteRevision.ToString(),
                ["environment_revision_id"] = environmentRevision.ToString(),
                ["planned_executions"] = planned,
                ["matrix"] = new JsonObject
                {
                    ["case_revision_ids"] = new JsonArray([.. caseRevisions.Select(id => (JsonNode)id.ToString())]),
                    ["variants"] = new JsonArray(new JsonObject { ["params"] = new JsonObject { ["browser"] = "chromium" } }),
                    ["target_envs"] = new JsonArray(EnvironmentKey),
                },
                ["shard_plan"] = new JsonObject
                {
                    ["shards"] = new JsonArray(new JsonObject { ["shard_id"] = "s0", ["from_index"] = 0, ["to_index"] = caseRevisions.Length }),
                },
                ["env_needs"] = new JsonObject { ["target_envs"] = new JsonArray(new JsonObject { ["target_env"] = EnvironmentKey }) },
            };
        }

        private Task<JsonElement> SendAsync(HttpMethod method, string url, IsolationUser caller, Guid org, object? body, params HttpStatusCode[] expected) =>
            SendAsync(method, url, caller.UserId, caller.Email, org, body, expected);

        /// <summary>
        /// One seeding request carrying <c>If-Match</c>: the authoring delete routes of 13.1.1 §5 need the row's
        /// <c>version</c> (AC19), exactly as the restore routes then need the tombstone's.
        /// </summary>
        private Task<JsonElement> SendIfMatchAsync(HttpMethod method, string url, IsolationUser caller, Guid org, string ifMatch, params HttpStatusCode[] expected) =>
            SendCoreAsync(method, url, caller.UserId, caller.Email, org, body: null, ifMatch, expected);

        /// <summary>
        /// Links <paramref name="requirement"/> to a checklist item through the route and returns the link id, pinning the
        /// requirement's head version the way a caller that read it would.
        /// </summary>
        private async Task<Guid> LinkRequirementAsync(IsolationUser admin, Guid org, Guid project, Guid requirement, Guid headVersion, Guid item) =>
            (await SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{project}/authoring/requirements/{requirement}/links",
                admin,
                org,
                new { checklist_item_id = item, expected_version_id = headVersion },
                HttpStatusCode.Created).ConfigureAwait(false)).GetProperty("link_id").GetGuid();

        /// <summary>
        /// The <c>version_no</c> a soft-deleted row keeps — the <c>If-Match</c> its restore route needs (13.1.1-T3,
        /// AC19) — read from route 22's per-entity history, because the delete routes answer 204 without a body.
        /// </summary>
        /// <param name="project">The project.</param>
        /// <param name="entityKind"><c>feature_node</c>, <c>checklist_item</c> or <c>manual_test_case</c>.</param>
        /// <param name="entityId">The soft-deleted row.</param>
        /// <param name="admin">The founder, who holds <c>authoring:read</c>.</param>
        /// <param name="org">The organization.</param>
        private async Task<int> DeletedVersionAsync(Guid project, string entityKind, Guid entityId, IsolationUser admin, Guid org)
        {
            var page = await SendAsync(
                HttpMethod.Get,
                $"/v1/projects/{project}/authoring/versions?entity_kind={entityKind}&entity_id={entityId:D}&limit=1",
                admin,
                org,
                body: null,
                HttpStatusCode.OK).ConfigureAwait(false);

            var items = page.GetProperty("items");
            if (items.GetArrayLength() == 0)
            {
                throw new InvalidOperationException(
                    $"seed: the timeline of {entityKind} {entityId} is empty after its delete, so no restore tag can be read");
            }

            return items[0].GetProperty("version_no").GetInt32();
        }

        private Task<JsonElement> SendAsync(HttpMethod method, string url, Guid? user, string? email, Guid? org, object? body, params HttpStatusCode[] expected) =>
            SendCoreAsync(method, url, user, email, org, body, ifMatch: null, expected);

        /// <summary>One seeding request: member headers when a user is given, an <c>Idempotency-Key</c> on every write.</summary>
        private async Task<JsonElement> SendCoreAsync(
            HttpMethod method,
            string url,
            Guid? user,
            string? email,
            Guid? org,
            object? body,
            string? ifMatch,
            params HttpStatusCode[] expected)
        {
            using var request = new HttpRequestMessage(method, url);
            if (user is { } u)
            {
                request.Headers.Add(IsolationApiFactory.UserHeader, u.ToString());
                if (email is not null)
                {
                    request.Headers.Add(IsolationApiFactory.EmailHeader, email);
                }
            }

            if (org is { } o)
            {
                request.Headers.Add(IsolationApiFactory.OrgHeader, o.ToString());
            }

            if (method != HttpMethod.Get && url != "/v1/ci/token")
            {
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
            }

            if (ifMatch is not null)
            {
                request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            }

            request.Content = body switch
            {
                null => null,
                JsonNode node => new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json"),
                _ => JsonContent.Create(body),
            };

            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!expected.Contains(response.StatusCode))
            {
                throw new InvalidOperationException(
                    $"seed: {method} {url} answered {(int)response.StatusCode}, expected {string.Join('/', expected.Select(s => (int)s))}: {text}");
            }

            using var document = JsonDocument.Parse(string.IsNullOrEmpty(text) ? "{}" : text);
            return document.RootElement.Clone();
        }

        private async Task<NpgsqlConnection> OpenOwnerAsync()
        {
            var connection = new NpgsqlConnection(ownerConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }

        /// <summary>
        /// One ready manual-run file of the run's pinned case, the completed upload's stored outcome: <c>ready</c> with a
        /// clean scan, owner the org admin so the isolation probes' own complete answers the stored outcome.
        /// </summary>
        private async Task<Guid> SeedManualEvidenceArtifactAsync(
            Guid org, Guid project, Guid ownerUserId, Guid run, Guid runCase)
        {
            var id = Guid.CreateVersion7();
            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            const string sql = """
                insert into public.artifact
                    (id, org_id, project_id, manual_run_id, manual_run_case_id, kind, object_key, media_type, checksum,
                     sensitivity, scan_state, state, bytes, owner_credential_id, file_name)
                values (@id, @org, @project, @run, @run_case, 'screenshot',
                    'org/' || @org::text || '/project/' || @project::text || '/input/' || @id::text,
                    'image/png', 'sha256:' || repeat('e', 64), 'normal', 'clean', 'ready', 1024,
                    'user:' || @owner::text, 'isolation screenshot.png')
                """;
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("project", project);
            command.Parameters.AddWithValue("run", run);
            command.Parameters.AddWithValue("run_case", runCase);
            command.Parameters.AddWithValue("owner", ownerUserId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return id;
        }

        /// <summary>
        /// One ready page file of a generated script, the completed upload's stored outcome: <c>ready</c> with a clean
        /// scan, owner the org admin so the isolation probes' own complete answers the stored outcome.
        /// </summary>
        private async Task<Guid> SeedScriptFileArtifactAsync(Guid org, Guid project, Guid ownerUserId, Guid script)
        {
            var id = Guid.CreateVersion7();
            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            const string sql = """
                insert into public.artifact
                    (id, org_id, project_id, generated_script_id, script_step_nos, kind, object_key, media_type,
                     checksum, sensitivity, scan_state, state, bytes, owner_credential_id)
                values (@id, @org, @project, @script, '{1}'::smallint[], 'a11y_snapshot',
                    'org/' || @org::text || '/project/' || @project::text || '/script/' || @script::text || '/' || @id::text,
                    'application/json', 'sha256:' || repeat('f', 64), 'sensitive', 'clean', 'ready', 128,
                    'user:' || @owner::text)
                """;
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("project", project);
            command.Parameters.AddWithValue("script", script);
            command.Parameters.AddWithValue("owner", ownerUserId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return id;
        }

        /// <summary>
        /// One requirement-input artifact with no run, the acknowledged upload's stored outcome: <c>ready</c> with a
        /// clean scan. The owner credential is the org admin's member credential, so the upload's owner is the caller
        /// the isolation probes use as the positive control.
        /// </summary>
        private async Task<Guid> SeedInputArtifactAsync(Guid org, Guid project, Guid ownerUserId)
        {
            var id = Guid.CreateVersion7();
            await using var connection = await OpenOwnerAsync().ConfigureAwait(false);
            const string sql = """
                insert into public.artifact
                    (id, org_id, project_id, kind, object_key, media_type, checksum, sensitivity,
                     scan_state, state, bytes, owner_credential_id, file_name)
                values (@id, @org, @project, 'requirement_document',
                    'org/' || @org::text || '/project/' || @project::text || '/input/' || @id::text,
                    'application/pdf', 'sha256:' || repeat('d', 64), 'sensitive',
                    'clean', 'ready', 512, 'user:' || @owner::text, 'isolation requirement.pdf')
                """;
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("org", org);
            command.Parameters.AddWithValue("project", project);
            command.Parameters.AddWithValue("owner", ownerUserId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return id;
        }
    }
}
