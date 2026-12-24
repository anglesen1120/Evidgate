using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>
/// Applies a manifest's suites to one project: a suite is found by slug or created, and its members are pinned to the
/// case revisions of the same push, so a member the push did not resolve refuses the whole request. Writes go through
/// <see cref="SuiteWriter"/>; each changed suite leaves the audit row the matching screen command would.
/// </summary>
internal sealed class SuiteRegistrar(ITenantDb db, ITenantScopeAccessor scopes, SuiteWriter writer, IAuditTrail audit)
{
    private const int MaxDetails = 50;

    private static readonly JsonSerializerOptions Snake = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Applies <paramref name="suites"/> in manifest order.</summary>
    /// <param name="projectId">The credential's project.</param>
    /// <param name="suites">The declared suites.</param>
    /// <param name="cases">The cases this push resolved.</param>
    /// <param name="actor">Who to name in the audit rows.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<Result<IReadOnlyList<RegisteredSuite>>> ApplyAsync(
        Guid projectId,
        IReadOnlyList<ManifestSuite> suites,
        IReadOnlyList<ResolvedCase> cases,
        AuditActor actor,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var revisions = await RevisionsAsync(orgId, suites, cases, cancellationToken).ConfigureAwait(false);

        var unknown = suites
            .SelectMany((suite, at) => suite.Members.Select((member, position) => (at, position, member.CaseAnnotationId)))
            .Where(member => !revisions.ContainsKey(member.CaseAnnotationId))
            .Take(MaxDetails)
            .Select(member => new ErrorDetail($"/suites/{member.at}/members/{member.position}", "unknown_case"))
            .ToList();
        if (unknown.Count > 0)
        {
            return Result.Failure<IReadOnlyList<RegisteredSuite>>(SuiteErrors.CrossProject(unknown));
        }

        var applied = new List<RegisteredSuite>(suites.Count);
        for (var index = 0; index < suites.Count; index++)
        {
            var one = await ApplyOneAsync(orgId, projectId, suites[index], revisions, actor, cancellationToken).ConfigureAwait(false);
            if (!one.IsSuccess)
            {
                return Result.Failure<IReadOnlyList<RegisteredSuite>>(At(one.Error!, index));
            }

            applied.Add(one.Value!);
        }

        return Result.Success<IReadOnlyList<RegisteredSuite>>(applied);
    }

    private async Task<Result<RegisteredSuite>> ApplyOneAsync(
        Guid orgId,
        Guid projectId,
        ManifestSuite suite,
        IReadOnlyDictionary<Guid, Guid> revisions,
        AuditActor actor,
        CancellationToken cancellationToken)
    {
        var existing = await db.QuerySingleOrDefaultAsync<NamedSuite>(
            SuiteReadSql.SuiteBySlug,
            new { org_id = orgId, project_id = projectId, slug = suite.Slug },
            cancellationToken).ConfigureAwait(false);

        var warnings = new List<string>();
        Guid suiteId;
        if (existing is null)
        {
            var created = await writer.CreateAsync(
                projectId, suite.Name, suite.Slug, suite.Platform, suite.Level, suite.Purpose, cancellationToken).ConfigureAwait(false);
            if (!created.IsSuccess)
            {
                return Result.Failure<RegisteredSuite>(created.Error!);
            }

            suiteId = created.Value!.Id;
            Record("suite.create", "suite", suiteId, projectId, actor);
        }
        else
        {
            suiteId = existing.Id;
            if (!string.Equals(existing.Name, suite.Name, StringComparison.Ordinal))
            {
                warnings.Add("the manifest's name differs from the stored name, which was kept");
            }
        }

        var body = await BodyAsync(orgId, existing?.HeadRevisionId, suite, revisions, cancellationToken).ConfigureAwait(false);
        var head = await writer.CreateRevisionAsync(suiteId, body, cancellationToken).ConfigureAwait(false);
        if (!head.IsSuccess)
        {
            return Result.Failure<RegisteredSuite>(head.Error!);
        }

        var revision = head.Value!;
        var moved = revision.Created || revision.HeadMoved;
        if (moved)
        {
            Record("suite_revision.create", "suite_revision", revision.SuiteRevisionId!.Value, projectId, actor);
        }

        warnings.AddRange(revision.Warnings);
        var result = existing is null
            ? RegisteredSuiteResults.Created
            : moved ? RegisteredSuiteResults.Updated : RegisteredSuiteResults.Unchanged;

        return Result.Success(new RegisteredSuite(suite.Slug, suiteId, revision.SuiteRevisionId!.Value, revision.RevisionNo, result, warnings));
    }

    /// <summary>
    /// The revision a manifest describes. Shard, retry and environment are not part of the manifest, so the head's are
    /// carried over: a push must not reset what someone set in the app.
    /// </summary>
    private async Task<CreateSuiteRevisionRequest> BodyAsync(
        Guid orgId,
        Guid? headRevisionId,
        ManifestSuite suite,
        IReadOnlyDictionary<Guid, Guid> revisions,
        CancellationToken cancellationToken)
    {
        var head = headRevisionId is { } revisionId
            ? await db.QuerySingleOrDefaultAsync<HeadDocuments>(
                SuiteReadSql.RevisionDocuments,
                new { org_id = orgId, revision_id = revisionId },
                cancellationToken).ConfigureAwait(false)
            : null;

        return new CreateSuiteRevisionRequest(
            [.. suite.Members.Select(member => new SuiteMemberInput(member.Ref, revisions[member.CaseAnnotationId], null, member.Required))],
            [.. suite.Edges.Select(edge => new SuiteEdgeInput(edge.Parent, edge.Child))],
            Document(head?.ShardStrategy),
            Document(head?.RetryPolicy),
            Document(head?.EnvironmentRequirements),
            suite.Platform,
            suite.Level,
            suite.Purpose);
    }

    /// <summary>Annotation id to the revision that holds the pushed content, for the cases the manifest names.</summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> RevisionsAsync(
        Guid orgId,
        IReadOnlyList<ManifestSuite> suites,
        IReadOnlyList<ResolvedCase> cases,
        CancellationToken cancellationToken)
    {
        var wanted = suites.SelectMany(suite => suite.Members).Select(member => member.CaseAnnotationId).ToHashSet();
        var named = cases.Where(item => wanted.Contains(item.AnnotationId)).ToList();
        if (named.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        var rows = JsonSerializer.Serialize(named.Select(item => new { item.CaseId, item.RevisionHash }), Snake);
        var ids = (await db.QueryAsync<CaseRevision>(
            SuiteReadSql.CaseRevisionIds, new { org_id = orgId, rows }, cancellationToken).ConfigureAwait(false))
            .ToDictionary(row => row.CaseId, row => row.Id);

        return named.ToDictionary(item => item.AnnotationId, item => ids[item.CaseId]);
    }

    private void Record(string action, string type, Guid id, Guid projectId, AuditActor actor)
    {
        audit.Describe(new AuditObject(type, id.ToString("D", CultureInfo.InvariantCulture), ProjectId: projectId));
        audit.Record(action, actor);
    }

    private static JsonElement? Document(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);

    // A revision rule names a member of one suite; the caller needs to know which suite.
    private static Error At(Error error, int index) =>
        error with
        {
            Details = error.Details is { Count: > 0 } details
                ? [.. details.Select(detail => detail with { Path = $"/suites/{index}{detail.Path}" })]
                : [new ErrorDetail($"/suites/{index}", "refused")],
        };

    private sealed class NamedSuite
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public Guid? HeadRevisionId { get; set; }
    }

    private sealed class HeadDocuments
    {
        public string ShardStrategy { get; set; } = string.Empty;

        public string RetryPolicy { get; set; } = string.Empty;

        public string EnvironmentRequirements { get; set; } = string.Empty;
    }

    private sealed class CaseRevision
    {
        public Guid CaseId { get; set; }

        public Guid Id { get; set; }
    }
}
