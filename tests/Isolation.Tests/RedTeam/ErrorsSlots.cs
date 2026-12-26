using System.Globalization;
using Isolation.Tests.Api;

namespace Isolation.Tests.RedTeam;

/// <summary>One org's side of a path: the ids its routes name.</summary>
internal sealed record Side(IsolationOrg Org, IsolationProject Project, Guid Artifact, IReadOnlyDictionary<string, Guid>? Rows);

/// <summary>
/// One kind of path parameter. An id slot answers the id that <see cref="Side"/> holds (null when it holds none); a
/// literal slot is no id and is sent unchanged.
/// </summary>
internal sealed record Slot(bool IsId, Func<Side, string?> Value);

/// <summary>
/// The closed table of path parameters, keyed by the literal segment before the parameter (two of them where one is
/// ambiguous). A route with an unlisted parameter fails by name, and so does an entry no route uses.
/// </summary>
internal static class ErrorsSlots
{
    internal static IReadOnlyDictionary<string, Slot> All { get; } = new Dictionary<string, Slot>(StringComparer.Ordinal)
    {
        ["projects/{p}"] = Id(s => s.Project.Id),
        ["orgs/{o}"] = Id(s => s.Org.Id),
        ["runs/{r}"] = Id(s => s.Project.RunIds[0]),
        ["runs/{run_id}"] = Id(s => s.Project.RunIds[0]),
        ["artifacts/{a}"] = Id(s => s.Artifact),
        ["environment-revisions/{id}"] = Id(s => s.Project.EnvironmentRevisionId),
        ["policies/{id}"] = Id(s => s.Project.PolicyRevisionId),
        ["reports/{report_id}"] = Row("report"),
        ["releases/{id}"] = Id(s => s.Project.ReleaseId),
        ["memberships/{m}"] = Id(s => s.Org.ExtraGrant.MembershipId),
        ["roles/{r}"] = Row("role"),
        ["tracker-connections/{c}"] = Row("connection"),
        ["issues/{operationId}"] = Row("operation"),
        ["tracker-item-links/{l}"] = Row("link"),
        ["ingest-tokens/{t}"] = Id(s => s.Project.ActiveTokenId),
        ["api-tokens/{t}"] = Id(s => s.Project.ApiTokenIds[0]),
        ["service-identities/{s}"] = Id(s => s.Org.ServiceIdentityIds[0]),
        ["webhook-endpoints/{e}"] = Id(s => s.Project.WebhookEndpointId),
        ["support-grants/{g}"] = Id(s => s.Org.SupportGrantIds[0]),
        ["cases/{c}"] = Id(s => s.Project.CaseIds[0]),
        ["manual-runs/cases/{c}"] = Id(s => s.Project.ManualRunCaseIds[0]),
        ["case-import-mappings/{m}"] = Id(s => s.Project.CaseImportIds[0]),
        ["drafts/{d}"] = Id(s => s.Project.DraftIds[0]),
        ["templates/{t}"] = Row("template"),
        ["fixtures/{f}"] = Id(s => s.Project.FixtureIds[0]),
        ["suites/{s}"] = Id(s => s.Project.SuiteIds[0]),
        ["suite-revisions/{r}"] = Id(s => s.Project.SuiteRevisionIds[0]),
        ["incidents/{i}"] = Id(s => s.Project.IncidentIds[0]),
        ["agent-pools/{pool}"] = Id(s => s.Org.AgentPoolId),
        ["jobs/{j}"] = Row("job"),
        ["reports/jobs/{j}"] = Id(s => s.Project.ReportJobId),
        ["candidates/{c}"] = Id(s => s.Project.CandidateIds[0]),
        ["optin-requests/{id}"] = Row("optin"),
        ["waivers/{w}"] = Id(s => s.Project.WaiverIds[0]),
        ["quarantine/{q}"] = Id(s => s.Project.QuarantineIds[0]),
        ["deploy-targets/{t}"] = Row("target"),
        ["inputs/{a}"] = Id(s => s.Project.AuthoringInputArtifactId),
        ["intakes/{i}"] = Id(s => s.Project.AuthoringIntakeId),
        ["generations/{g}"] = Id(s => s.Project.AuthoringGenerationId),
        ["manual-runs/{r}"] = Id(s => s.Project.ManualRunIds[0]),
        ["files/{a}"] = Id(s => s.Project.ManualEvidenceArtifactId),
        ["nodes/{n}"] = Id(s => s.Project.AuthoringNodeIds[0]),
        ["checklist-items/{i}"] = Id(s => s.Project.AuthoringItemId),
        ["changes/{c}"] = Id(s => s.Project.AuthoringChangeId),
        ["requirements/{r}"] = Id(s => s.Project.AuthoringRequirementId),
        ["links/{l}"] = Id(s => s.Project.AuthoringRequirementLinkId),
        ["links/{c}"] = Id(s => s.Project.CaseIds[0]),
        ["manual-cases/{m}"] = Id(s => s.Project.AuthoringManualCaseId),
        ["reports/{r}"] = Id(s => s.Project.ReportId),
        ["shares/{s}"] = Id(s => s.Project.ReportShareId),
        ["versions/{v}"] = Id(s => s.Project.AuthoringVersionId),
        ["role-profiles/{id}"] = Id(s => s.Project.RoleProfileId),
        ["generated-scripts/{s}"] = Id(s => s.Project.GeneratedScriptIds[0]),
        ["generated-scripts/artifacts/{a}"] = Id(s => s.Project.ScriptFileArtifactId),
        ["sessions/{s}"] = Row("session"),
        ["users/{u}"] = Id(s => s.Org.Admin.UserId),
        ["hosted-origins/{origin}"] = Row("origin"),
        ["oidc/{provider}"] = Literal("red-team"),
        ["link/{provider}"] = Literal("red-team"),
        ["tracker-connections/{provider}"] = Literal("linear"),
        ["environments/{e}"] = Literal(IsolationWorld.EnvironmentKey),
        ["versions/{version_no}"] = Literal("1"),
        ["artifact-kind-policy/{kind}"] = Literal("screenshot"),
    };

    private static Slot Id(Func<Side, Guid> value) => new(true, side => Text(value(side)));

    private static Slot Row(string kind) =>
        new(true, side => side.Rows is null ? null : Text(side.Rows[kind]));

    private static Slot Literal(string value) => new(false, _ => value);

    private static string Text(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
