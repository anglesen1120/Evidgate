using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Isolation.Tests.Api;

namespace Isolation.Tests.RedTeam;

/// <summary>What the same request with the token's own project must answer, so a refusal is no vacuous pass.</summary>
internal enum OwnAnswer
{
    /// <summary>A 2xx, and at least one row when the body is a list.</summary>
    Rows,

    /// <summary>The row is found: neither 401, 403, 404 nor a server error.</summary>
    Found,

    /// <summary>The credential and the route work: neither 401, 403 nor a server error (a 404 for want of data is fine).</summary>
    Reaches,
}

/// <summary>One project's real ids: the world's rows plus one ready raw report this suite inserted.</summary>
internal sealed record SiblingTarget(IsolationProject Project, Guid Artifact);

/// <summary>One route a project-bound credential may call, and how to address it with a given project's ids.</summary>
internal sealed partial record SiblingTokenRoute(
    string Key,
    Func<SiblingTarget, string[]> Ids,
    OwnAnswer Own,
    bool RealIds = true,
    Func<SiblingTarget, JsonNode?>? Body = null,
    string? IfMatch = null)
{
    /// <summary>The route as the inventories compare it.</summary>
    public ApiRoute Route { get; } = new(Key[..Key.IndexOf(' ', StringComparison.Ordinal)], Key[(Key.IndexOf(' ', StringComparison.Ordinal) + 1)..]);

    /// <summary>True when the path names the project.</summary>
    public bool HasProject => Route.Template.Contains("{p}", StringComparison.Ordinal);

    /// <summary>
    /// The request: <paramref name="path"/> fills <c>{p}</c>, <paramref name="ids"/> every other placeholder and the
    /// body. Equal targets are the token's own request; two targets name one project's id with another's rows.
    /// </summary>
    public ProbeRequest Build(SiblingTarget path, SiblingTarget ids)
    {
        var others = Ids(ids);
        var next = 0;
        var url = Placeholder().Replace(Route.Template, match => match.Value == "{p}"
            ? path.Project.Id.ToString("D", CultureInfo.InvariantCulture)
            : others[next++]);
        return new ProbeRequest(new HttpMethod(Route.Method), url, Body?.Invoke(ids), IfMatch);
    }

    [GeneratedRegex(@"\{[^}]+\}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Placeholder();
}

/// <summary>
/// The closed tables of routes a <c>HomeProject</c> credential may open, per credential kind. A served route the
/// credential may open and no row lists, or a row whose route is gone, fails the inventory test by name.
/// </summary>
internal static class SiblingTokenRoutes
{
    /// <summary>The permissions whose operations a <c>ci_producer</c> opens.</summary>
    public static readonly string[] CiPermissions =
        ["artifact:write", "case:write", "decision:read", "event:write", "run:create", "suite:plan_read", "suite:write"];

    private static readonly Func<SiblingTarget, string[]> None = _ => [];

    /// <summary>Every route a project API token may open (reads, and the two reviewed writes).</summary>
    public static IReadOnlyList<SiblingTokenRoute> ApiToken { get; } =
    [
        .. new[]
        {
            "GET /v1/projects/{p}",
            "GET /v1/projects/{p}/api-tokens",
            "GET /v1/projects/{p}/authoring/changes",
            "GET /v1/projects/{p}/authoring/checklist-items",
            "GET /v1/projects/{p}/authoring/generations",
            "GET /v1/projects/{p}/authoring/manual-cases",
            "GET /v1/projects/{p}/authoring/reports",
            "GET /v1/projects/{p}/authoring/requirements",
            "GET /v1/projects/{p}/authoring/tree",
            "GET /v1/projects/{p}/authoring/versions",
            "GET /v1/projects/{p}/cases",
            "GET /v1/projects/{p}/drafts",
            "GET /v1/projects/{p}/fixtures",
            "GET /v1/projects/{p}/generated-scripts",
            "GET /v1/projects/{p}/incidents",
            "GET /v1/projects/{p}/ingest-tokens",
            "GET /v1/projects/{p}/manual-runs",
            "GET /v1/projects/{p}/quarantine",
            "GET /v1/projects/{p}/releases",
            "GET /v1/projects/{p}/runs",
            "GET /v1/projects/{p}/suites",
            "GET /v1/projects/{p}/waivers",
            "GET /v1/projects/{p}/webhook-endpoints",
        }.Select(key => new SiblingTokenRoute(key, None, OwnAnswer.Rows, RealIds: false)),
        .. new[]
        {
            "GET /v1/projects/{p}/ai-settings",
            "GET /v1/projects/{p}/ai-settings/templates",
            "GET /v1/projects/{p}/ai-settings/versions",
            "GET /v1/projects/{p}/artifact-kind-policy",
            "GET /v1/projects/{p}/authoring/export",
            "GET /v1/projects/{p}/case-import-mappings",
            "GET /v1/projects/{p}/authoring/inputs/upload-policy",
            "GET /v1/projects/{p}/deploy-targets",
            "GET /v1/projects/{p}/policies/head",
            "GET /v1/projects/{p}/policy-activation",
            "GET /v1/projects/{p}/retention",
            "GET /v1/projects/{p}/role-profiles",
            "GET /v1/projects/{p}/runs/decision-counts",
            "GET /v1/projects/{p}/tracker-bugs",
            "GET /v1/projects/{p}/tracker-connections",
            "GET /v1/projects/{p}/tracker-item-links",
            "GET /v1/projects/{p}/webhook-deliveries",
        }.Select(key => new SiblingTokenRoute(key, None, OwnAnswer.Reaches, RealIds: false)),
        By("GET /v1/artifacts/{a}", t => [D(t.Artifact)], OwnAnswer.Found),
        By("GET /v1/artifacts/{a}/download-url", t => [D(t.Artifact)], OwnAnswer.Reaches),
        By("GET /v1/environment-revisions/{id}", t => [D(t.Project.EnvironmentRevisionId)], OwnAnswer.Rows),
        By("GET /v1/releases/{id}", t => [D(t.Project.ReleaseId)], OwnAnswer.Rows),
        By("GET /v1/releases/{id}/decision", t => [D(t.Project.ReleaseId)], OwnAnswer.Rows),
        By("GET /v1/runs/{r}", t => [D(t.Project.RunId)], OwnAnswer.Rows),
        By("GET /v1/runs/{r}/artifacts", t => [D(t.Project.RunId)], OwnAnswer.Rows),
        By("GET /v1/runs/{r}/attempts", t => [D(t.Project.RunId)], OwnAnswer.Rows),
        By("GET /v1/runs/{r}/decision", t => [D(t.Project.RunId)], OwnAnswer.Rows),
        By("GET /v1/runs/{r}/reports", t => [D(t.Project.RunId)], OwnAnswer.Rows),
        By("GET /v1/runs/{r}/reports/{report_id}/comparison", t => [D(t.Project.RunId), D(Guid.CreateVersion7())], OwnAnswer.Reaches),
        By("GET /v1/runs/{run_id}/evidence-revisions", t => [D(t.Project.RunId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/ai-settings/versions/{version_no}", _ => ["1"], OwnAnswer.Reaches, realIds: false),
        By("GET /v1/projects/{p}/authoring/changes/{c}", t => [D(t.Project.AuthoringChangeId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/inputs/{a}", t => [D(t.Project.AuthoringInputArtifactId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/manual-cases/{m}", t => [D(t.Project.AuthoringManualCaseId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/reports/jobs/{j}", t => [D(t.Project.ReportJobId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/reports/{r}", t => [D(t.Project.ReportId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/reports/{r}/download", t => [D(t.Project.ReportId)], OwnAnswer.Reaches),
        By("GET /v1/projects/{p}/authoring/reports/{r}/shares", t => [D(t.Project.ReportId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/requirements/{r}", t => [D(t.Project.AuthoringRequirementId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/requirements/{r}/coverage", t => [D(t.Project.AuthoringRequirementId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/requirements/{r}/versions", t => [D(t.Project.AuthoringRequirementId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/authoring/versions/{v}", t => [D(t.Project.AuthoringVersionId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/deploy-targets/{t}", _ => [D(Guid.CreateVersion7())], OwnAnswer.Reaches, realIds: false),
        By("GET /v1/projects/{p}/generated-scripts/{s}", t => [D(t.Project.GeneratedScriptIds[0])], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/generated-scripts/{s}/revision", t => [D(t.Project.ApprovedScriptId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/generated-scripts/{s}/artifacts", t => [D(t.Project.GeneratedScriptIds[0])], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/role-profiles/{id}", t => [D(t.Project.RoleProfileId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/role-profiles/{id}/versions", t => [D(t.Project.RoleProfileId)], OwnAnswer.Rows),
        By("GET /v1/projects/{p}/tracker-connections/{c}/resources", _ => [D(Guid.CreateVersion7())], OwnAnswer.Reaches, realIds: false),
        By("GET /v1/projects/{p}/tracker-connections/{c}/sync", _ => [D(Guid.CreateVersion7())], OwnAnswer.Reaches, realIds: false),
        By("GET /v1/projects/{p}/webhook-endpoints/{e}", t => [D(t.Project.WebhookEndpointId)], OwnAnswer.Rows),
        By("POST /v1/projects/{p}/generated-scripts", None, OwnAnswer.Reaches,
            body: t => t.Project.ScriptRegistration.Body(t.Project.ManualRunApprovedCaseId)),
        By("POST /v1/projects/{p}/generated-scripts/context", None, OwnAnswer.Reaches,
            body: t => GeneratedScriptSeed.ContextBody(t.Project.ManualRunApprovedCaseId)),
        By("POST /v1/projects/{p}/generated-scripts/{s}/artifacts/upload-url", t => [D(t.Project.GeneratedScriptIds[0])],
            OwnAnswer.Reaches, body: _ => PageFile()),
        // The seeded file is its member's: the token's own request is refused as an unknown file.
        By("POST /v1/projects/{p}/generated-scripts/{s}/artifacts/{a}/complete",
            t => [D(t.Project.GeneratedScriptIds[0]), D(t.Project.ScriptFileArtifactId)], OwnAnswer.Reaches),
    ];

    /// <summary>Every route a <c>ci_producer</c> may open, found by the permissions of <see cref="CiPermissions"/>.</summary>
    public static IReadOnlyList<SiblingTokenRoute> CiProducer { get; } =
    [
        By("POST /v1/projects/{p}/manifests", None, OwnAnswer.Reaches, body: t => Manifest(t.Project)),
        By("POST /v1/projects/{p}/runs", None, OwnAnswer.Reaches,
            body: t => new JsonObject { ["manifest_id"] = D(t.Project.ManifestId) }),
        By("POST /v1/projects/{p}/releases", None, OwnAnswer.Reaches, body: t => new JsonObject
        {
            ["name"] = "sibling release " + Guid.CreateVersion7().ToString("N", CultureInfo.InvariantCulture),
            ["components"] = new JsonArray(new JsonObject
            {
                ["component_key"] = "web",
                ["digest"] = "sha256:" + new string('a', 64),
                ["environment_revision_id"] = D(t.Project.EnvironmentRevisionId),
            }),
        }),
        By("POST /v1/projects/{p}/case-import-mappings", None, OwnAnswer.Reaches, body: t => new JsonObject
        {
            ["producer_id"] = "junit",
            ["suite_key"] = string.Empty,
            ["name"] = "sibling mapping",
            ["case_id"] = D(t.Project.CaseIds[0]),
        }),
        // These two bodies name no row of any project, so a mixed request would be a plain own one.
        By("POST /v1/projects/{p}/suites", None, OwnAnswer.Reaches, realIds: false, body: _ =>
        {
            var slug = "sib-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12];
            return new JsonObject { ["name"] = slug, ["slug"] = slug };
        }),
        By("PATCH /v1/projects/{p}/cases/{c}", t => [D(t.Project.CaseIds[0])], OwnAnswer.Found,
            body: _ => new JsonObject { ["requirement_ref"] = "REQ-sibling" }),
        By("PATCH /v1/cases/{c}", t => [D(t.Project.CaseIds[0])], OwnAnswer.Reaches,
            body: _ => new JsonObject { ["name"] = "sibling probe" }, ifMatch: "\"1\""),
        By("POST /v1/case-import-mappings/{m}/resolve", t => [D(t.Project.CaseImportIds[0])], OwnAnswer.Reaches,
            body: _ => new JsonObject { ["action"] = "dismiss" }),
        By("POST /v1/runs/{r}/events", t => [D(t.Project.RunId)], OwnAnswer.Reaches, body: _ => EventBatch()),
        By("POST /v1/runs/{r}/finalize", t => [D(t.Project.RunId)], OwnAnswer.Reaches, body: _ => new JsonObject
        {
            ["producer_id"] = "shard-1",
            ["shard"] = 1,
            ["last_sequence"] = 0,
            ["count"] = 0,
            ["manifest_hash"] = "sha256:" + new string('a', 64),
        }),
        By("POST /v1/runs/{r}/rerun", t => [D(t.Project.RunId)], OwnAnswer.Reaches,
            body: _ => new JsonObject { ["rerun_scope"] = "full" }),
        By("POST /v1/runs/{r}/reprocess", t => [D(t.Project.RunId)], OwnAnswer.Reaches, body: t => new JsonObject
        {
            ["raw_report_id"] = D(t.Artifact),
            ["parser_version"] = "1.1.0",
        }),
        By("GET /v1/runs/{r}/decision", t => [D(t.Project.RunId)], OwnAnswer.Rows),
        By("POST /v1/artifacts/upload-url", None, OwnAnswer.Reaches, body: t => new JsonObject
        {
            ["run_id"] = D(t.Project.RunId),
            ["producer_id"] = "sibling-producer",
            ["execution_key"] = new string('a', 64),
            ["attempt_no"] = 1,
            ["kind"] = "trace",
            ["media_type"] = "application/json",
            ["bytes"] = 1024,
            ["sha256"] = "sha256:" + new string('b', 64),
        }),
        By("POST /v1/artifacts/{a}/complete", t => [D(t.Artifact)], OwnAnswer.Reaches),
        By("POST /v1/releases/{id}/runs", t => [D(t.Project.ReleaseId)], OwnAnswer.Reaches,
            body: t => new JsonObject { ["run_id"] = D(t.Project.RunId) }),
        By("GET /v1/releases/{id}/decision", t => [D(t.Project.ReleaseId)], OwnAnswer.Rows),
        By("POST /v1/suites/{s}/revisions", t => [D(t.Project.SuiteIds[0])], OwnAnswer.Reaches, body: t => new JsonObject
        {
            ["members"] = new JsonArray([.. t.Project.CaseRevisionIds
                .Select(id => (JsonNode)new JsonObject { ["case_revision_id"] = D(id) })]),
        }),
        By("GET /v1/suite-revisions/{r}/execution-plan", t => [D(t.Project.SuiteRevisionIds[0])], OwnAnswer.Rows),

        // Last: its own-project push is a tree sync that marks the other cases missing.
        By("POST /v1/projects/{p}/case-registrations", None, OwnAnswer.Reaches, realIds: false, body: _ => new JsonObject
        {
            ["commit_sha"] = "aaaaaaa1111111",
            ["files"] = new JsonArray(new JsonObject
            {
                ["path"] = "tests/sibling.spec.ts",
                ["content"] = $"// evidgate.id: {Guid.CreateVersion7()}\ntest('x', () => {{}});",
            }),
        }),
    ];

    private static string D(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static SiblingTokenRoute By(
        string key,
        Func<SiblingTarget, string[]> ids,
        OwnAnswer own,
        bool realIds = true,
        Func<SiblingTarget, JsonNode?>? body = null,
        string? ifMatch = null) => new(key, ids, own, realIds, body, ifMatch);

    private static JsonObject PageFile() => new()
    {
        ["kind"] = "a11y_snapshot",
        ["media_type"] = "application/json",
        ["bytes"] = 1024,
        ["sha256"] = "sha256:" + new string('b', 64),
        ["step_nos"] = new JsonArray(1),
    };

    private static JsonObject EventBatch() => new()
    {
        ["events"] = new JsonArray(new JsonObject
        {
            ["schema_version"] = 1,
            ["event_id"] = Guid.CreateVersion7().ToString(),
            ["producer_id"] = "sibling-producer",
            ["sequence"] = 1,
            ["execution_key"] = new string('a', 64),
            ["attempt_no"] = 1,
            ["type"] = "run.log",
            ["occurred_at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["ext"] = new JsonObject { ["schema"] = "playwright/1" },
        }),
    };

    // The seeder's manifest shape: the isolation cases keep their own copy private.
    private static JsonObject Manifest(IsolationProject project)
    {
        var planned = new JsonArray();
        foreach (var revision in project.CaseRevisionIds)
        {
            planned.Add(new JsonObject
            {
                ["case_revision_id"] = D(revision),
                ["variant"] = new JsonObject { ["params"] = new JsonObject { ["browser"] = "chromium" } },
                ["target_env"] = IsolationWorld.EnvironmentKey,
            });
        }

        return new JsonObject
        {
            ["schema_version"] = 1,
            ["suite_revision_id"] = D(project.SuiteRevisionIds[0]),
            ["environment_revision_id"] = D(project.EnvironmentRevisionId),
            ["planned_executions"] = planned,
            ["matrix"] = new JsonObject
            {
                ["case_revision_ids"] = new JsonArray([.. project.CaseRevisionIds.Select(id => (JsonNode)D(id))]),
                ["variants"] = new JsonArray(new JsonObject { ["params"] = new JsonObject { ["browser"] = "chromium" } }),
                ["target_envs"] = new JsonArray(IsolationWorld.EnvironmentKey),
            },
            ["shard_plan"] = new JsonObject
            {
                ["shards"] = new JsonArray(new JsonObject { ["shard_id"] = "s0", ["from_index"] = 0, ["to_index"] = project.CaseRevisionIds.Count }),
            },
            ["env_needs"] = new JsonObject { ["target_envs"] = new JsonArray(new JsonObject { ["target_env"] = IsolationWorld.EnvironmentKey }) },
        };
    }
}
