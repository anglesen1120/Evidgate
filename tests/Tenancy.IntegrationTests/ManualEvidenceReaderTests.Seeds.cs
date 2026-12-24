using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ManualEvidenceReaderTests
{
    private static readonly DateTimeOffset BaseTime =
        DateTimeOffset.Parse("2026-12-24T10:00:00Z", CultureInfo.InvariantCulture);

    private static DateTimeOffset At(int minutes) => BaseTime.AddMinutes(minutes);

    private static string Hash(char fill) => "sha256:" + new string(fill, 64);

    private static string ResultsJson(params object[] results) =>
        "[" + string.Join(",", results.Select(result => JsonSerializer.Serialize(result, result.GetType()))) + "]";

    private static Guid[] Ordered(params Guid[] ids) =>
        [.. ids.OrderBy(id => id.ToString("D"), StringComparer.Ordinal)];

    private async Task<ManualRunWorld> StartAsync() =>
        await ManualRunWorld.StartAsync(_fixture, _hosts);

    private static async Task<T> WithReaderAsync<T>(
        ManualRunWorld world,
        Func<IManualEvidenceReader, CancellationToken, ValueTask<T>> read)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var reader = services.ServiceProvider.GetRequiredService<IManualEvidenceReader>();
        return await read(reader, cancellationToken).ConfigureAwait(false);
    }

    private static Task<ManualEvidenceRead> ReadAsync(
        ManualRunWorld world, Guid projectId, Guid releaseId, int limit) =>
        WithReaderAsync(world, (reader, token) => reader.ReadBoundAsync(projectId, releaseId, limit, token));

    private static Task<ManualRequiredCases> ResolveAsync(
        ManualRunWorld world, ManualCaseSelector selector, int limit = 2000) =>
        WithReaderAsync(world, (reader, token) => reader.ResolveRequiredAsync(world.Project, selector, limit, token));

    private static async Task<(int Cases, int Statements)> CountResolveAsync(
        ManualRunWorld world, ManualCaseSelector selector)
    {
        var (statements, result) = await WithCountingReaderAsync(
            world,
            (reader, token) => reader.ResolveRequiredAsync(world.Project, selector, 2000, token)).ConfigureAwait(false);
        return (result.Cases.Count, statements);
    }

    private static async Task<(int Revisions, int Statements)> CountReadAsync(
        ManualRunWorld world, Guid projectId, Guid releaseId, int limit)
    {
        var (statements, result) = await WithCountingReaderAsync(
            world,
            (reader, token) => reader.ReadBoundAsync(projectId, releaseId, limit, token)).ConfigureAwait(false);
        return (result.Revisions.Count, statements);
    }

    private static async Task<(int Statements, T Result)> WithCountingReaderAsync<T>(
        ManualRunWorld world,
        Func<ManualEvidenceReader, CancellationToken, ValueTask<T>> read)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeAccessor>();
        var db = new CountingTenantDb(services.ServiceProvider.GetRequiredService<ITenantDb>());
        var reader = new ManualEvidenceReader(db, scopes);
        var result = await read(reader, cancellationToken).ConfigureAwait(false);
        return (db.Statements, result);
    }

    private const string VersionCheck = "manual_evidence_revision_canonical_version_check";

    /// <summary>Seeds a closed bound run with its frozen revision through the real triggers.</summary>
    private static async Task<Guid> SeedRevisionAsync(
        ManualRunWorld world,
        Guid releaseId,
        string componentsHash,
        DateTimeOffset closedAt,
        string resultsJson,
        int canonicalVersion = 1,
        Guid? revisionId = null,
        Guid? orgId = null,
        Guid? projectId = null)
    {
        var revision = revisionId ?? Guid.CreateVersion7();
        var run = Guid.CreateVersion7();
        var org = orgId ?? world.Org;
        var project = projectId ?? world.Project;
        var closed = closedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        var insert = $"""
            insert into public.manual_run
                (id, org_id, project_id, name, build_label, release_id, state, closed_at, release_components_hash)
            values ('{run:D}', '{org:D}', '{project:D}', 'Evidence run {closed}', 'build-1', '{releaseId:D}', 'closed',
                    '{closed}'::timestamptz, '{componentsHash}');
            insert into public.manual_evidence_revision
                (id, org_id, project_id, manual_run_id, release_id, release_components_hash, results, content_hash,
                 closed_at, canonical_version)
            values ('{revision:D}', '{org:D}', '{project:D}', '{run:D}', '{releaseId:D}', '{componentsHash}',
                    $json${resultsJson}$json$::jsonb, 'sha256:' || repeat('a', 64), '{closed}'::timestamptz,
                    {canonicalVersion});
            """;
        if (canonicalVersion > 2)
        {
            // Only a row from a newer writer carries such a version. The check is lifted and restored in one
            // transaction, so no other test of the shared database ever sees the table without it.
            insert = $"""
                begin;
                alter table public.manual_evidence_revision drop constraint if exists {VersionCheck};
                {insert}
                set constraints all immediate;
                alter table public.manual_evidence_revision
                    add constraint {VersionCheck} check (canonical_version in (1, 2)) not valid;
                commit;
                """;
        }

        await world.ExecuteAsync(insert).ConfigureAwait(false);
        return revision;
    }

    private static async Task<SeededCase> SeedCaseAsync(
        ManualRunWorld world,
        Guid itemId,
        string code,
        string priority = "high",
        string state = "approved",
        int[]? versions = null)
    {
        var id = Guid.CreateVersion7();
        var versionNumbers = versions ?? [1];
        var versionIds = versionNumbers.ToDictionary(number => number, _ => Guid.CreateVersion7());
        await world.ExecuteAsync($"""
            insert into public.manual_test_case
                (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', '{itemId:D}', '{code}', 'Case {code}',
                    {ManualRunJson.NoSteps}::jsonb, '{priority}', '{state}', 'manual');
            """).ConfigureAwait(false);
        if (versionNumbers.Length > 0)
        {
            var rows = string.Join(
                ",\n",
                versionNumbers.Select(number => string.Create(
                    CultureInfo.InvariantCulture,
                    $"('{versionIds[number]:D}', '{world.Org:D}', '{world.Project:D}', 'manual_test_case', '{id:D}', {number}, gen_random_uuid(), 'create', jsonb_build_object('title', 'Case'), 'sha256:' || repeat('e', 64), 'manual')")));
            await world.ExecuteAsync($"""
                insert into public.authoring_version
                    (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content,
                     content_hash, source)
                values {rows};
                """).ConfigureAwait(false);
        }

        return new SeededCase(id, versionIds);
    }

    private static async Task<Guid> SeedNodeAsync(
        ManualRunWorld world, Guid parentId, string title, int position)
    {
        var id = Guid.CreateVersion7();
        await world.ExecuteAsync($"""
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', '{parentId:D}', 'category', '{title}', {position});
            """).ConfigureAwait(false);
        return id;
    }

    private static async Task<Guid> SeedItemAsync(
        ManualRunWorld world, Guid featureNodeId, string title, int position)
    {
        var id = Guid.CreateVersion7();
        await world.ExecuteAsync($"""
            insert into public.checklist_item
                (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', '{featureNodeId:D}', '{title}', 'medium', 'active',
                    'manual', {position});
            """).ConfigureAwait(false);
        return id;
    }

    private static async Task<SeededRequirement> SeedRequirementAsync(ManualRunWorld world, string title)
    {
        var requirementId = Guid.CreateVersion7();
        var versionId = Guid.CreateVersion7();
        await world.ExecuteAsync($"""
            insert into public.requirement (id, org_id, project_id, kind, title, head_version_no)
            values ('{requirementId:D}', '{world.Org:D}', '{world.Project:D}', 'user_story', '{title}', 1);
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values ('{versionId:D}', '{world.Org:D}', '{world.Project:D}', '{requirementId:D}', 1,
                    'Requirement body', 'sha256:' || repeat('a', 64), 'manual');
            """).ConfigureAwait(false);
        return new SeededRequirement(requirementId, versionId);
    }

    private static async Task LinkRequirementAsync(
        ManualRunWorld world, SeededRequirement requirement, Guid? itemId = null, Guid? caseId = null)
    {
        var item = itemId is { } itemValue ? $"'{itemValue:D}'" : "null";
        var testCase = caseId is { } caseValue ? $"'{caseValue:D}'" : "null";
        await world.ExecuteAsync($"""
            insert into public.requirement_link
                (id, org_id, project_id, requirement_id, requirement_version_id, checklist_item_id, manual_test_case_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{requirement.RequirementId:D}',
                    '{requirement.VersionId:D}', {item}, {testCase});
            """).ConfigureAwait(false);
    }

    private sealed record SeededCase(Guid Id, IReadOnlyDictionary<int, Guid> Versions);

    private sealed record SeededRequirement(Guid RequirementId, Guid VersionId);

    /// <summary>A delegating <see cref="ITenantDb"/> counting the commands issued through it.</summary>
    private sealed class CountingTenantDb(ITenantDb inner) : ITenantDb
    {
        internal int Statements { get; private set; }

        public DbConnection Connection => inner.Connection;

        public DbTransaction Transaction => inner.Transaction;

        public Task<IReadOnlyList<T>> QueryAsync<T>(
            string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.QueryAsync<T>(sql, parameters, cancellationToken);
        }

        public Task<T?> QuerySingleOrDefaultAsync<T>(
            string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.QuerySingleOrDefaultAsync<T>(sql, parameters, cancellationToken);
        }

        public Task<int> ExecuteAsync(
            string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.ExecuteAsync(sql, parameters, cancellationToken);
        }

        public Task<T?> ScalarAsync<T>(
            string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.ScalarAsync<T>(sql, parameters, cancellationToken);
        }
    }
}
