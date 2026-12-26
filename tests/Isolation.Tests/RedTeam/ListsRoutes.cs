namespace Isolation.Tests.RedTeam;

/// <summary>One served <c>GET</c> route that answers a collection, and how the attacks read it.</summary>
/// <param name="Template">The normalised route template.</param>
/// <param name="Url">The address of the collection on one side.</param>
internal sealed record ListsRoute(string Template, Func<ListsSide, string> Url)
{
    /// <summary>The body member holding the rows; null when the whole body is the collection.</summary>
    public string? Items { get; init; } = "items";

    /// <summary>The route answers a page at a time.</summary>
    public bool Paged { get; init; } = true;

    /// <summary>The query member a cursor travels in.</summary>
    public string Cursor { get; init; } = "cursor";

    /// <summary>The body member naming the next page.</summary>
    public string Next { get; init; } = "next_cursor";

    /// <summary>A platform catalogue both organizations share: it has no own rows.</summary>
    public bool Global { get; init; }

    /// <summary>The route reads across the organization's projects, so the sibling's rows belong in it.</summary>
    public bool OrgWide { get; init; }

    /// <summary>Only a holder of <c>healing:triage</c> may read it.</summary>
    public bool Triage { get; init; }
}

/// <summary>
/// The closed table of every <c>/v1</c> <c>GET</c> route: it is either a collection with a probe or named as
/// something else with the reason. A route the host serves and the table does not know fails the inventory test.
/// </summary>
internal static class ListsRoutes
{
    public static IReadOnlyList<ListsRoute> All { get; } =
    [
        Org("/v1/orgs", _ => "/v1/orgs") with { Paged = false },
        Org("/v1/orgs/{o}/agent-pools"),
        Org("/v1/orgs/{o}/audit"),
        Org("/v1/orgs/{o}/audit/export") with { Items = null, Paged = false },
        Org("/v1/orgs/{o}/healing/optin-requests") with { Triage = true },
        Org("/v1/orgs/{o}/memberships"),
        Org("/v1/orgs/{o}/projects"),
        Org("/v1/orgs/{o}/security-events"),
        Org("/v1/orgs/{o}/service-identities"),
        Org("/v1/orgs/{o}/support-grants"),
        Org("/v1/orgs/{o}/usage/summary") with { Items = "metrics" },
        Org("/v1/templates", _ => "/v1/templates"),
        new("/v1/permissions", _ => "/v1/permissions") { Global = true },
        new("/v1/roles", _ => "/v1/roles") { Global = true },
        new("/v1/role-prompt-templates", _ => "/v1/role-prompt-templates") { Global = true },
        new("/v1/policies/{id}/revisions", s => $"/v1/policies/{s.Project.PolicyRevisionId}/revisions"),
        new("/v1/cases/{c}/revisions", s => $"/v1/cases/{s.Project.CaseIds[0]}/revisions"),
        new("/v1/suite-revisions/{r}", s => $"/v1/suite-revisions/{s.Project.SuiteRevisionIds[0]}") { Items = "members", Paged = false },
        new("/v1/suite-revisions/{r}/execution-plan", s => $"/v1/suite-revisions/{s.Project.SuiteRevisionIds[0]}/execution-plan")
        {
            Items = "members",
        },
        new("/v1/manual-runs/{r}", s => $"/v1/manual-runs/{s.Project.ManualRunIds[0]}") { Items = "cases" },
        new("/v1/runs/{run_id}/evidence-revisions", s => $"/v1/runs/{s.AttemptRunId}/evidence-revisions"),
        new("/v1/runs/{r}/attempts", s => $"/v1/runs/{s.AttemptRunId}/attempts"),
        new("/v1/runs/{r}/artifacts", s => $"/v1/runs/{s.FileRunId}/artifacts"),
        new("/v1/runs/{r}/reports", s => $"/v1/runs/{s.FileRunId}/reports"),
        new("/v1/runs/{r}/reports/{report_id}/comparison", s => $"/v1/runs/{s.FileRunId}/reports/{s.Id("report-1")}/comparison")
        {
            Items = "cases",
        },
        Project("ai-settings/templates") with { Paged = false, Global = true },
        Project("ai-settings/versions"),
        Project("api-tokens"),
        Project("authoring/changes"),
        Project("authoring/checklist-items"),
        Project("authoring/export", _ => "authoring/export?format=csv") with { Items = null, Paged = false },
        Project("authoring/generations"),
        Project("authoring/manual-cases"),
        Project("authoring/reports"),
        Project("authoring/reports/{r}/shares", s => $"authoring/reports/{s.Project.ReportId}/shares"),
        Project("authoring/requirements"),
        Project("authoring/requirements/{r}/coverage", s => $"authoring/requirements/{s.Project.AuthoringRequirementId}/coverage")
            with { Items = "cases", Cursor = "after_code", Next = "next_code" },
        Project("authoring/requirements/{r}/versions", s => $"authoring/requirements/{s.Project.AuthoringRequirementId}/versions"),
        Project("authoring/tree"),
        Project("authoring/versions"),
        Project("case-import-mappings"),
        Project("cases"),
        Project("deploy-targets") with { Paged = false },
        Project("drafts"),
        Project("fixtures"),
        Project("generated-scripts"),
        Project("generated-scripts/{s}/artifacts", s => $"generated-scripts/{s.Project.GeneratedScriptIds[0]}/artifacts")
            with { Paged = false },
        Project("healing/candidates") with { Triage = true },
        Project("hosted-origins") with { Paged = false },
        Project("incidents") with { Triage = true },
        Project("ingest-tokens"),
        Project("manual-runs"),
        Project("quarantine"),
        Project("releases"),
        Project("role-profiles"),
        Project("role-profiles/{id}/versions", s => $"role-profiles/{s.Project.RoleProfileId}/versions"),
        Project("runs"),
        Project("suites"),
        Project("tracker-bugs"),
        Project("tracker-connections") with { Paged = false },
        Project("tracker-item-links", s => $"tracker-item-links?manual_test_case_id={s.Project.AuthoringManualCaseId}")
            with { Paged = false },
        Project("waivers"),
        Project("webhook-deliveries"),
        Project("webhook-endpoints"),
    ];

    /// <summary>The served <c>GET</c> routes that are no collection, by the reason each is one of those.</summary>
    public static IReadOnlyDictionary<string, string> NotLists { get; } = Grouped(
        ("one object read by its id",
        [
            "/v1/artifacts/{a}", "/v1/cases/{c}", "/v1/drafts/{d}", "/v1/environment-revisions/{id}",
            "/v1/fixtures/{f}", "/v1/healing/candidates/{c}", "/v1/incidents/{i}", "/v1/orgs/{o}",
            "/v1/orgs/{o}/agent-pools/{pool}", "/v1/orgs/{o}/memberships/{m}", "/v1/policies/{id}",
            "/v1/projects/{p}", "/v1/projects/{p}/ai-settings/versions/{version_no}",
            "/v1/projects/{p}/authoring/changes/{c}", "/v1/projects/{p}/authoring/generations/{g}",
            "/v1/projects/{p}/authoring/inputs/{a}", "/v1/projects/{p}/authoring/intakes/{i}",
            "/v1/projects/{p}/authoring/manual-cases/{m}", "/v1/projects/{p}/authoring/reports/jobs/{j}",
            "/v1/projects/{p}/authoring/reports/{r}", "/v1/projects/{p}/authoring/requirements/{r}",
            "/v1/projects/{p}/authoring/versions/{v}", "/v1/projects/{p}/deploy-targets/{t}",
            "/v1/projects/{p}/generated-scripts/{s}", "/v1/projects/{p}/generated-scripts/{s}/revision",
            "/v1/projects/{p}/role-profiles/{id}", "/v1/projects/{p}/tracker/issues/{operationId}",
            "/v1/projects/{p}/webhook-endpoints/{e}", "/v1/releases/{id}", "/v1/runs/{r}", "/v1/suites/{s}",
            "/v1/templates/{t}",
        ]),
        ("one comparison of two revisions, attacked through its query in the filter tests",
        [
            "/v1/suite-revisions/{r}/diff",
        ]),
        ("one settings, head, decision or summary object of its scope",
        [
            "/v1/healing/switch", "/v1/manual-runs/{r}/summary", "/v1/me", "/v1/me/permissions", "/v1/orgs/{o}/ai-credit",
            "/v1/orgs/{o}/notification-preferences", "/v1/projects/{p}/ai-settings",
            "/v1/projects/{p}/artifact-kind-policy", "/v1/projects/{p}/authoring/inputs/upload-policy",
            "/v1/projects/{p}/policies/head", "/v1/projects/{p}/policy-activation", "/v1/projects/{p}/retention",
            "/v1/projects/{p}/runs/decision-counts", "/v1/projects/{p}/testability",
            "/v1/projects/{p}/tracker-connections/{c}/sync", "/v1/releases/{id}/decision", "/v1/runs/{r}/decision",
        ]),
        ("a file or its bytes for one object",
        [
            "/v1/artifacts/{a}/download-url", "/v1/projects/{p}/authoring/reports/{r}/download",
            "/v1/projects/{p}/generated-scripts/{s}/content",
        ]),
        ("reached without a tenant credential: sign-in, share link or provider callback",
        [
            "/v1/auth/link/pending", "/v1/auth/oidc/{provider}/callback", "/v1/auth/oidc/{provider}/start",
            "/v1/auth/providers", "/v1/shared-report", "/v1/tracker-connections/{provider}/callback",
        ]),
        ("lists the caller's own browser sessions; a header-authenticated caller has none",
        [
            "/v1/auth/sessions",
        ]),
        ("asks the tracker provider, not the database",
        [
            "/v1/projects/{p}/tracker-connections/{c}/resources",
        ]));

    /// <summary>The route of <paramref name="template"/>.</summary>
    public static ListsRoute Of(string template) => All.Single(route => route.Template == template);

    private static ListsRoute Org(string template, Func<ListsSide, string>? url = null) =>
        new(template, url ?? (side => template.Replace("{o}", side.Org.Id.ToString(), StringComparison.Ordinal))) { OrgWide = true };

    private static ListsRoute Project(string tail, Func<ListsSide, string>? url = null) =>
        new($"/v1/projects/{{p}}/{tail}", side => $"/v1/projects/{side.Project.Id}/{(url is null ? tail : url(side))}");

    private static Dictionary<string, string> Grouped(params (string Reason, string[] Templates)[] groups) =>
        groups.SelectMany(group => group.Templates.Select(template => (template, group.Reason)))
            .ToDictionary(entry => entry.template, entry => entry.Reason, StringComparer.Ordinal);
}
