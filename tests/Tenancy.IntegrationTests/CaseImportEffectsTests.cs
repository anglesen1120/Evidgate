using System.Net;
using Evidgate.Modules.Catalog.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What a decision writes and what it must not touch: one audit row without reported text, one imported provenance row,
/// and evidence, revision and decision rows byte-for-byte unchanged.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportEffectsTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private const string SecretName = "ghost_secret_name";

    private const string SecretSuite = "secret_suite";

    private static readonly string[] EvidenceTables =
        ["event", "case_attempt", "test_revision", "evidence_revision", "release_decision", "test_case"];

    private readonly PostgresTenancyFixture _fixture = fixture;

    private Task<CaseImportWorld> StartAsync() => CaseImportWorld.StartAsync(_fixture, hosts);

    [Fact]
    public async Task Resolve_WritesOneAuditRowWithoutReportedText_OneImportedSource_AndChangesNoEvidence()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity(SecretSuite, SecretName));
        var caseId = (await world.RegisterCasesAsync(("tests/a.py", "case-a")))[0];
        var row = (await world.RowsAsync()).Single();
        var before = await SnapshotAsync(world);

        var answer = await world.ResolveAsync(row.Id, caseId);

        CaseImportWorld.ShouldBeStatus(answer, HttpStatusCode.OK);
        var after = await SnapshotAsync(world);
        after.ShouldBe(before);

        var audits = await AuditAsync(world);
        audits.Count.ShouldBe(1);
        audits[0].Action.ShouldBe("case_import.resolve");
        audits[0].ObjectType.ShouldBe("case_import_identity");
        audits[0].ObjectId.ShouldBe(row.Id.ToString("D"));
        audits[0].Metadata.ShouldNotContain(SecretName);
        audits[0].Metadata.ShouldNotContain(SecretSuite);

        var source = await world.Fixture.ScalarAsync<string>(
            world.Database,
            $"select source || '|' || raw_key || '|' || commit_sha from public.case_identity_source where org_id = '{world.Org:D}' and case_id = '{caseId:D}' and source = 'imported'");
        source.ShouldStartWith("imported|pytest-junitxml:sha256:");
        source.ShouldNotContain(SecretName);
        source.ShouldEndWith("|abcdef0123456");
        (await world.CountAsync("case_identity_source", "source = 'imported'")).ShouldBe(1);

        var repeat = await world.ResolveAsync(row.Id, caseId);

        CaseImportWorld.ShouldBeStatus(repeat, HttpStatusCode.OK);
        (await AuditAsync(world)).Count.ShouldBe(1);
        (await world.CountAsync("case_identity_source", "source = 'imported'")).ShouldBe(1);
    }

    [Fact]
    public async Task Create_WritesOneAuditRow_AndRepeatWritesNone()
    {
        await using var world = await StartAsync();
        var caseId = (await world.RegisterCasesAsync(("tests/a.py", "case-a")))[0];

        var created = await world.CreateAsync(SecretSuite, SecretName, caseId);

        CaseImportWorld.ShouldBeStatus(created, HttpStatusCode.Created);
        var audits = await AuditAsync(world);
        audits.Count.ShouldBe(1);
        audits[0].Action.ShouldBe("case_import.create");
        audits[0].Metadata.ShouldNotContain(SecretName);
        audits[0].Metadata.ShouldNotContain(SecretSuite);

        var repeat = await world.CreateAsync(SecretSuite, SecretName, caseId);

        CaseImportWorld.ShouldBeStatus(repeat, HttpStatusCode.OK);
        (await AuditAsync(world)).Count.ShouldBe(1);
    }

    private static async Task<List<string>> SnapshotAsync(CaseImportWorld world)
    {
        var snapshot = new List<string>();
        foreach (var table in EvidenceTables)
        {
            snapshot.Add(table + ":" + await world.Fixture.ScalarAsync<string>(
                world.Database,
                $"select count(*)::text || '|' || coalesce(md5(string_agg(t::text, '|' order by t::text)), '') "
                + $"from public.{table} t where t.org_id = '{world.Org:D}'"));
        }

        return snapshot;
    }

    private static async Task<List<(string Action, string? ObjectType, string? ObjectId, string Metadata)>> AuditAsync(CaseImportWorld world)
    {
        var rows = new List<(string, string?, string?, string)>();
        var count = await world.CountAsync("audit_log", "action like 'case_import.%'");
        for (var index = 0; index < count; index++)
        {
            var text = await world.Fixture.ScalarAsync<string>(
                world.Database,
                "select jsonb_build_object('action', action, 'object_type', object_type, 'object_id', object_id, "
                + "'metadata', coalesce(metadata, '{}'::jsonb))::text from public.audit_log "
                + $"where org_id = '{world.Org:D}' and action like 'case_import.%' order by seq offset {index} limit 1");
            using var document = System.Text.Json.JsonDocument.Parse(text);
            var root = document.RootElement;
            rows.Add((
                root.GetProperty("action").GetString()!,
                root.GetProperty("object_type").GetString(),
                root.GetProperty("object_id").GetString(),
                root.GetProperty("metadata").GetRawText()));
        }

        return rows;
    }
}
