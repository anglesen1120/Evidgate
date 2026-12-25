using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Domain;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;
using Npgsql;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>
/// The one write path of suites and suite revisions: the explicit routes and the CI registration both create a suite
/// and append a revision through here, so the taxonomy rules, slug uniqueness, hash idempotency, head movement and
/// lock handling cannot differ between them. The caller owns the audit entries and the result's status code.
/// </summary>
internal sealed class SuiteWriter(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    SuiteRevisionPlanner planner,
    IFixtureRegistry fixtures)
{
    private static readonly JsonSerializerOptions Snake = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Creates a suite (<c>POST /v1/projects/{p}/suites</c>, 03.2.1 §5): 404 for an invisible project, 409 <c>suite_slug_taken</c>.</summary>
    /// <param name="projectId">The project from the route.</param>
    /// <param name="name">Display name.</param>
    /// <param name="slug">Slug unique inside the project.</param>
    /// <param name="platform">Taxonomy of the suite; null means <c>web</c>.</param>
    /// <param name="level">Its level; null means the platform's default level.</param>
    /// <param name="purpose">Its purpose; null means <c>regression</c>.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<Result<SuiteDto>> CreateAsync(
        Guid projectId,
        string name,
        string slug,
        string? platform,
        string? level,
        string? purpose,
        CancellationToken cancellationToken)
    {
        // The permission check compares a token with the project it is bound to, never with the one in the route.
        if (CatalogScope.Project(projectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<SuiteDto>(mismatch);
        }

        var exists = await db.ScalarAsync<int?>(CatalogReadSql.ProjectExists, new { project_id = projectId }, cancellationToken).ConfigureAwait(false);
        if (exists is null)
        {
            return Result.Failure<SuiteDto>(CatalogErrors.ProjectNotFound);
        }

        if (CatalogSecretRule.NameCarriesSecret(slug))
        {
            return Result.Failure<SuiteDto>(SuiteErrors.SecretValueRejected([new ErrorDetail("/slug", "secret_value")]));
        }

        var resolved = ResolveTaxonomy(platform, level, purpose);
        if (!resolved.IsSuccess)
        {
            return Result.Failure<SuiteDto>(resolved.Error!);
        }

        var id = Guid.CreateVersion7();
        try
        {
            await db.ExecuteAsync(
                SuiteReadSql.InsertSuite,
                new
                {
                    id,
                    org_id = scopes.Require().OrgId,
                    project_id = projectId,
                    name = name.Trim(),
                    slug,
                    platform = resolved.Value.Platform,
                    level = resolved.Value.Level,
                    purpose = resolved.Value.Purpose,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation && exception.ConstraintName == "suite_project_slug_key")
        {
            return Result.Failure<SuiteDto>(SuiteErrors.SlugTaken);
        }

        var created = await db.QuerySingleOrDefaultAsync<SuiteDto>(SuiteReadSql.SuiteById, new { suite_id = id }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the suite was inserted in this transaction yet cannot be read back");

        return Result.Success(created, 201);
    }

    /// <summary>
    /// Creates a suite revision (<c>POST /v1/suites/{s}/revisions</c>, 03.2.1 AC1–AC5). The suite row is locked first,
    /// which serialises the allocation of <c>revision_no</c>: two concurrent creates get n and n+1, never a lost
    /// revision. Identical content returns the existing revision and allocates nothing.
    /// </summary>
    /// <param name="suiteId">The suite.</param>
    /// <param name="body">The authored revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task<Result<SuiteRevisionHead>> CreateRevisionAsync(
        Guid suiteId,
        CreateSuiteRevisionRequest body,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;

        // Everything that only reads — validation, membership, normalisation, hash and payloads — runs before the
        // suite row is locked: a plan can be expensive and nothing it reads changes, so the lock covers statements.
        var peek = await db.QuerySingleOrDefaultAsync<SuiteRow>(SuiteReadSql.SuiteForRead, new { suite_id = suiteId }, cancellationToken).ConfigureAwait(false);
        if (peek is null || CatalogScope.Project(peek.ProjectId, principals, tenant) is not null)
        {
            return Result.Failure<SuiteRevisionHead>(SuiteErrors.SuiteNotFound);
        }

        var peekedTaxonomy = peek.AsTaxonomy();
        var planned = await planner.PlanAsync(db, fixtures, peek.ProjectId, body, peekedTaxonomy, cancellationToken).ConfigureAwait(false);
        if (!planned.IsSuccess)
        {
            return Result.Failure<SuiteRevisionHead>(planned.Error!);
        }

        var (failure, suite) = await LockActiveAsync(suiteId, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return Result.Failure<SuiteRevisionHead>(failure);
        }

        // A concurrent revision may have moved the head (and the taxonomy with it) between the peek and this lock, so
        // the inherited values planned above can be stale: re-plan against the locked row, or an omitted `purpose`
        // would silently revert the newer value and the hash would pin the reverted taxonomy.
        if (suite!.AsTaxonomy() != peekedTaxonomy)
        {
            planned = await planner.PlanAsync(db, fixtures, suite.ProjectId, body, suite.AsTaxonomy(), cancellationToken).ConfigureAwait(false);
            if (!planned.IsSuccess)
            {
                return Result.Failure<SuiteRevisionHead>(planned.Error!);
            }
        }

        var plan = planned.Value;
        var existing = await db.QuerySingleOrDefaultAsync<ExistingRevision>(
            SuiteReadSql.ExistingByHash,
            new { org_id = orgId, suite_id = suiteId, revision_hash = plan.RevisionHash },
            cancellationToken).ConfigureAwait(false);
        return existing is not null
            ? await ReuseAsync(suite, existing, plan, cancellationToken).ConfigureAwait(false)
            : await InsertAsync(orgId, suite, plan, BuildPayloads(plan), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Locks the suite row after the peek: 404 when gone, 409 when archived, 503 when another writer holds it.</summary>
    private async Task<(Error? Failure, SuiteRow? Suite)> LockActiveAsync(Guid suiteId, CancellationToken cancellationToken)
    {
        // A bounded wait: a stuck holder surfaces as 503 and a retry, not as a pile of waiting requests.
        await db.ExecuteAsync("select set_config('lock_timeout', '5000', true)", null, cancellationToken).ConfigureAwait(false);
        SuiteRow? suite;
        try
        {
            suite = await db.QuerySingleOrDefaultAsync<SuiteRow>(SuiteReadSql.SuiteForUpdate, new { suite_id = suiteId }, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == "55P03")
        {
            return (new Error(ApiErrorCode.Unavailable, "the suite is being changed by another request; retry shortly", 503), null);
        }

        if (suite is null)
        {
            return (SuiteErrors.SuiteNotFound, null);
        }

        return suite.Status != "active" ? (SuiteErrors.Archived, null) : (null, suite);
    }

    private static Result<(string Platform, string Level, string Purpose)> ResolveTaxonomy(string? platform, string? level, string? purpose)
    {
        var resolvedPlatform = platform is null ? Taxonomy.Default.Platform : Taxonomy.Canonical(platform, Taxonomy.Platforms);
        if (resolvedPlatform is null)
        {
            return Result.Failure<(string Platform, string Level, string Purpose)>(SuiteErrors.Invalid(
                "platform must be one of web, api, unit or mobile", [new ErrorDetail("/platform", "invalid_value")]));
        }

        // A new suite has no members, so it carries no variant that could name a native mobile platform: `mobile` here
        // would be a promise no runner can keep. The rule is the revision rule (AC4), decided on evidence this request
        // does not have, so the answer and the reason are the same.
        if (resolvedPlatform == "mobile")
        {
            return Result.Failure<(string Platform, string Level, string Purpose)>(SuiteErrors.Invalid(
                "a mobile suite needs a member whose variant names a native mobile platform (android, ios); a browser variant is device emulation and belongs to a web suite",
                [new ErrorDetail("/platform", "mobile_capability_required")]));
        }

        var resolvedLevel = level is null ? Taxonomy.DefaultLevelFor(resolvedPlatform) : Taxonomy.Canonical(level, Taxonomy.Levels);
        if (resolvedLevel is null)
        {
            return Result.Failure<(string Platform, string Level, string Purpose)>(SuiteErrors.Invalid(
                "level must be one of unit, integration, e2e or smoke", [new ErrorDetail("/level", "invalid_value")]));
        }

        var resolvedPurpose = purpose is null ? Taxonomy.Default.Purpose : Taxonomy.Canonical(purpose, Taxonomy.Purposes);
        if (resolvedPurpose is null)
        {
            return Result.Failure<(string Platform, string Level, string Purpose)>(SuiteErrors.Invalid(
                "purpose must be one of regression, smoke, release_gate or exploratory", [new ErrorDetail("/purpose", "invalid_value")]));
        }

        return Result.Success((resolvedPlatform, resolvedLevel, resolvedPurpose));
    }

    /// <summary>Re-submitting a stored content makes it the head again: the head follows the content, so a revert is visible.</summary>
    private async Task<Result<SuiteRevisionHead>> ReuseAsync(
        SuiteRow suite,
        ExistingRevision existing,
        SuiteRevisionPlan plan,
        CancellationToken cancellationToken)
    {
        var moved = suite.HeadRevisionId != existing.Id || suite.AsTaxonomy() != plan.Taxonomy;
        if (moved)
        {
            await db.ExecuteAsync(
                SuiteReadSql.SetHeadAndTaxonomy,
                new { suite_id = suite.Id, revision_id = existing.Id, platform = plan.Taxonomy.Platform, level = plan.Taxonomy.Level, purpose = plan.Taxonomy.Purpose },
                cancellationToken).ConfigureAwait(false);
        }

        return Result.Success(new SuiteRevisionHead(
            existing.Id, existing.RevisionNo, plan.RevisionHash, existing.Status, false, plan.Warnings, moved,
            plan.Taxonomy.Platform, plan.Taxonomy.Level, plan.Taxonomy.Purpose));
    }

    private async Task<Result<SuiteRevisionHead>> InsertAsync(
        Guid orgId,
        SuiteRow suite,
        SuiteRevisionPlan plan,
        Payloads payloads,
        CancellationToken cancellationToken)
    {
        var revisionNo = await db.ScalarAsync<int>(SuiteReadSql.NextRevisionNo, new { org_id = orgId, suite_id = suite.Id }, cancellationToken).ConfigureAwait(false);
        var revisionId = Guid.CreateVersion7();

        if (payloads.Variants is not null)
        {
            await db.ExecuteAsync(SuiteReadSql.InsertVariants, new { org_id = orgId, project_id = suite.ProjectId, rows = payloads.Variants }, cancellationToken).ConfigureAwait(false);
        }

        await db.ExecuteAsync(
            SuiteReadSql.InsertRevision,
            new
            {
                id = revisionId,
                org_id = orgId,
                suite_id = suite.Id,
                revision_no = revisionNo,
                revision_hash = plan.RevisionHash,
                platform = plan.Taxonomy.Platform,
                level = plan.Taxonomy.Level,
                purpose = plan.Taxonomy.Purpose,
                shard = plan.ShardJson,
                retry = plan.RetryJson,
                environment = plan.EnvironmentJson,
                created_by = principals.Current?.UserId,
            },
            cancellationToken).ConfigureAwait(false);

        if (payloads.Members is not null)
        {
            var inserted = await db.ExecuteAsync(
                SuiteReadSql.InsertMembers,
                new { org_id = orgId, revision_id = revisionId, project_id = suite.ProjectId, rows = payloads.Members },
                cancellationToken).ConfigureAwait(false);
            if (inserted != plan.Members.Count)
            {
                throw new InvalidOperationException("suite members were not all inserted; the transaction is rolled back");
            }
        }

        if (payloads.Edges is not null)
        {
            await db.ExecuteAsync(SuiteReadSql.InsertEdges, new { org_id = orgId, revision_id = revisionId, rows = payloads.Edges }, cancellationToken).ConfigureAwait(false);
        }

        await db.ExecuteAsync(
            SuiteReadSql.SetHeadAndTaxonomy,
            new { suite_id = suite.Id, revision_id = revisionId, platform = plan.Taxonomy.Platform, level = plan.Taxonomy.Level, purpose = plan.Taxonomy.Purpose },
            cancellationToken).ConfigureAwait(false);

        return Result.Success(new SuiteRevisionHead(
            revisionId, revisionNo, plan.RevisionHash, "draft", true, plan.Warnings, true,
            plan.Taxonomy.Platform, plan.Taxonomy.Level, plan.Taxonomy.Purpose), 201);
    }

    private static string Json<T>(IEnumerable<T> rows) => JsonSerializer.Serialize(rows, Snake);

    /// <summary>The set-based payloads of one plan; rebuilt when the plan is re-made under the lock.</summary>
    /// <param name="plan">The plan whose members and edges are written.</param>
    private static Payloads BuildPayloads(SuiteRevisionPlan plan)
    {
        var variants = plan.Members.Count == 0
            ? null
            : Json(plan.Members.Select(member => member.Variant).DistinctBy(variant => variant.Hash)
                // One global order, or two suites inserting shared variants could deadlock.
                .OrderBy(variant => variant.Hash, StringComparer.Ordinal)
                .Select(variant => new VariantRow(Guid.CreateVersion7(), variant.Hash, JsonSerializer.Deserialize<JsonElement>(variant.ParamsJson))));
        var memberIds = plan.Members.Select(_ => Guid.CreateVersion7()).ToArray();
        var members = plan.Members.Count == 0
            ? null
            : Json(plan.Members.Select((member, ordinal) => new MemberRow(memberIds[ordinal], member.CaseRevisionId, member.Variant.Hash, ordinal, member.Required)));
        var edges = plan.Edges.Count == 0
            ? null
            : Json(plan.Edges.Select(edge => new EdgeRow(Guid.CreateVersion7(), memberIds[edge.Parent], memberIds[edge.Child])));

        return new Payloads(variants, members, edges);
    }

    private sealed record Payloads(string? Variants, string? Members, string? Edges);

    private sealed record VariantRow(Guid Id, string VariantHash, JsonElement Params);

    private sealed record MemberRow(Guid Id, Guid CaseRevisionId, string VariantHash, int Ordinal, bool Required);

    private sealed record EdgeRow(Guid Id, Guid Parent, Guid Child);

    private sealed class SuiteRow
    {
        public Guid Id { get; set; }

        public Guid ProjectId { get; set; }

        public string Status { get; set; } = string.Empty;

        public Guid? HeadRevisionId { get; set; }

        public string Platform { get; set; } = "web";

        public string Level { get; set; } = "e2e";

        public string Purpose { get; set; } = "regression";

        /// <summary>The three columns as one value; named as a method so it never shadows the <see cref="Domain.Taxonomy"/> catalogue.</summary>
        public SuiteTaxonomy AsTaxonomy() => new(Platform, Level, Purpose);
    }

    private sealed class ExistingRevision
    {
        public Guid Id { get; set; }

        public int RevisionNo { get; set; }

        public string Status { get; set; } = string.Empty;
    }
}
