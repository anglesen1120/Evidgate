using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Npgsql;
using Shouldly;

namespace Tenancy.IntegrationTests;

public sealed partial class IncidentRecordingTests
{
    // Each row is a valid model label except for what the named guard refuses.
    private sealed record RefusedInsert(
        string Constraint,
        string Evidence = "[]",
        string Source = "model",
        string Label = "unknown",
        string? RuleId = null,
        string? RuleVersion = null,
        string? Reason = null,
        bool Authored = false,
        int Version = 1,
        bool Superseded = false);

    private static readonly RefusedInsert[] RefusedInserts =
    [
        new("incident_label_evidence_check",
            """[{"type":"error_text","id":"019f0000-0000-7000-8000-000000000001"}]"""),
        new("incident_label_evidence_check",
            """[{"type":"attempt","id":"019f0000-0000-7000-8000-000000000001","text":"secret"}]"""),
        new("incident_label_evidence_check", """[{"type":"artifact","id":"checkout-submit-button"}]"""),
        new("incident_label_evidence_check", """[{"type":"rule","id":"checkout-submit"}]"""),
        new("incident_label_evidence_check",
            """[[{"type":"attempt","id":"019f0000-0000-7000-8000-000000000001"}]]"""),
        new("incident_label_evidence_check", """[{"type":"attempt","id":"an error text"}]"""),
        new("incident_label_reason_check", Source: "human", Reason: new string('x', 501), Authored: true),
        new("incident_label_label_check", Label: "flaky"),
        new("incident_label_source_check", Source: "robot"),
        new("incident_label_rule_check", RuleId: "no_rule", RuleVersion: "tr1"),
        new("incident_label_rule_id_check", Source: "rule", RuleId: "Not A Rule", RuleVersion: "tr1"),
        new("incident_label_rule_version_check", Source: "rule", RuleId: "no_rule", RuleVersion: "TR.1"),
        new("incident_label_author_check", Source: "human"),
        new("incident_label_version_check", Version: 0),
        new("incident_label_inserted_current", Superseded: true),
    ];

    private async Task AssertInsertRefusalsAsync(World world, Guid incident)
    {
        foreach (var refused in RefusedInserts)
        {
            await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org);
            var error = await scope.CaptureErrorAsync(
                """
                insert into public.incident_label
                  (id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs, reason, created_by,
                   version, superseded_by)
                values (@id, @org_id, @incident_id, @label, @source, @rule_id::text, @rule_version::text,
                        @evidence::jsonb, @reason::text, @created_by::uuid, @version, @superseded_by::uuid)
                """,
                ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("incident_id", incident),
                ("label", refused.Label), ("source", refused.Source), ("evidence", refused.Evidence),
                ("rule_id", (object?)refused.RuleId ?? DBNull.Value),
                ("rule_version", (object?)refused.RuleVersion ?? DBNull.Value),
                ("reason", (object?)refused.Reason ?? DBNull.Value),
                ("created_by", refused.Authored ? (object)Guid.CreateVersion7() : DBNull.Value),
                ("version", refused.Version),
                ("superseded_by", refused.Superseded ? (object)Guid.CreateVersion7() : DBNull.Value));
            var row = $"{refused.Constraint}: {refused.Evidence}";
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, row);
            error.ConstraintName.ShouldBe(refused.Constraint, row);
        }
    }
}
