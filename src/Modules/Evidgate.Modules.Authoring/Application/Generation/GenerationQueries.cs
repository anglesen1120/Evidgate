using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>One newest-first page of a project's generations (<c>GET …/authoring/generations</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Action">The action filter, or null.</param>
/// <param name="State">The state filter, or null.</param>
/// <param name="From">The inclusive lower bound of <c>created_at</c>, or null.</param>
/// <param name="To">The exclusive upper bound of <c>created_at</c>, or null.</param>
/// <param name="Cursor">The opaque cursor of the previous page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded.</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListGenerationsQuery(
    Guid ProjectId,
    string? Action,
    string? State,
    DateTimeOffset? From,
    DateTimeOffset? To,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<GenerationListResponse>>;

/// <summary>The closed vocabularies of the generation routes.</summary>
internal static class GenerationVocabulary
{
    /// <summary>The actions the table accepts.</summary>
    internal static readonly string[] Actions =
        ["checklist", "test_case", "rebuild", "translate", "release_summary", "failure_triage"];

    /// <summary>The states the table accepts.</summary>
    internal static readonly string[] States = ["queued", "running", "succeeded", "failed", "blocked", "canceled"];

    /// <summary>The stages progress may name.</summary>
    internal static readonly string[] Stages = ["queued", "generate", "validate"];
}

/// <summary>Handler of <see cref="ListGenerationsQuery"/>: summaries only, order <c>(created_at desc, id desc)</c>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListGenerationsQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<ListGenerationsQuery, Result<GenerationListResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<GenerationListResponse>> Handle(ListGenerationsQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListGenerationsQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<GenerationListResponse>(refusal);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<GenerationListResponse>(requestError);
        }

        DateTimeOffset? afterCreatedAt = null;
        Guid? afterId = null;
        if (query.Cursor is not null)
        {
            if (!KeysetCursor.TryDecodeDescending(query.Cursor, out var createdAt, out var id))
            {
                return Result.Failure<GenerationListResponse>(
                    AuthoringErrors.Invalid("/cursor", "invalid", "the cursor is not one this list issued"));
            }

            afterCreatedAt = createdAt;
            afterId = id;
        }

        var rows = await db.QueryAsync<AuthoringGenerationQuerySql.ListRow>(
            AuthoringGenerationQuerySql.List,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = query.ProjectId,
                action = query.Action,
                state = query.State,
                from_at = query.From?.ToUniversalTime(),
                to_at = query.To?.ToUniversalTime(),
                after_created_at = afterCreatedAt,
                after_id = afterId,
                limit = query.Limit + 1,
            },
            cancellationToken).ConfigureAwait(false);

        var page = rows.Take(query.Limit).Select(ToSummary).ToList();
        var last = rows.Count > query.Limit ? rows[query.Limit - 1] : null;
        var next = last is null
            ? null
            : KeysetCursor.EncodeDescending(RequirementTime.Utc(last.CreatedAt), last.Id);

        return Result.Success(new GenerationListResponse(page, next));
    }

    private static GenerationSummaryDto ToSummary(AuthoringGenerationQuerySql.ListRow row) =>
        new(
            row.Id,
            row.Action,
            row.State,
            row.OutcomeCode,
            row.ModelTier,
            row.CostMicro,
            row.CacheHit,
            RequirementTime.Utc(row.CreatedAt));
}

/// <summary>One generation of the project (<c>GET …/authoring/generations/{g}</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="GenerationId">The generation from the route.</param>
internal sealed record GetGenerationQuery(Guid ProjectId, Guid GenerationId) : IQuery<Result<GenerationDetailDto>>;

/// <summary>Handler of <see cref="GetGenerationQuery"/>; a generation of another project answers 404 like a missing one.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="resultTexts">The stored text of a result text run.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetGenerationQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ResultTextReader resultTexts) : IQueryHandler<GetGenerationQuery, Result<GenerationDetailDto>>
{
    private const int ShortWaitBound = 1;

    /// <inheritdoc />
    public async ValueTask<Result<GenerationDetailDto>> Handle(GetGenerationQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetGenerationQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<GenerationDetailDto>(refusal);
        }

        var orgId = scopes.Require().OrgId;
        var row = await db.QuerySingleOrDefaultAsync<AuthoringGenerationQuerySql.DetailRow>(
            AuthoringGenerationQuerySql.Detail,
            new { org_id = orgId, project_id = query.ProjectId, id = query.GenerationId },
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<GenerationDetailDto>(
                AuthoringErrors.NotFound("the generation does not exist in this project"));
        }

        var live = row.State is "queued" or "running";
        var etaClass = live ? await EtaClassAsync(orgId, row, cancellationToken).ConfigureAwait(false) : null;
        var pins = GenerationRunStore.ParseInputRefs(row.InputRefs);
        var requirements = pins.RequirementVersionIds.Count == 0
            ? null
            : await RequirementPinsAsync(orgId, query.ProjectId, pins.RequirementVersionIds, cancellationToken)
                .ConfigureAwait(false);

        GenerationResultTextDto? resultText = null;
        if (row.State == "succeeded" && GenerationActionSpec.IsResultTextKind(row.Action))
        {
            var (text, denied) = await resultTexts
                .ReadAsync(orgId, query.ProjectId, row.Id, row.Action, pins, cancellationToken)
                .ConfigureAwait(false);
            if (denied is not null)
            {
                return Result.Failure<GenerationDetailDto>(denied);
            }

            resultText = text;
        }

        return Result.Success(Detail(row, etaClass, requirements, pins.BugId) with { ResultText = resultText });
    }

    private static GenerationDetailDto Detail(
        AuthoringGenerationQuerySql.DetailRow row,
        string? etaClass,
        IReadOnlyList<GenerationRequirementPinDto>? requirements,
        Guid? bugId) =>
        new(
            row.Id,
            row.Version,
            row.Action,
            row.State,
            row.OutcomeCode,
            ProgressOf(row.Progress, etaClass),
            row.CacheHit,
            row.CostMicro,
            RequirementTime.Utc(row.CreatedAt),
            row.StartedAt is { } started ? RequirementTime.Utc(started) : null,
            row.FinishedAt is { } finished ? RequirementTime.Utc(finished) : null,
            row.AiRunId,
            Parse(row.AiSettingsRef),
            Parse(row.RoleProfileRef),
            row.PromptVersion,
            row.OutputSchemaVersion,
            row.Model,
            row.ModelTier,
            row.InputHash,
            Elements(row.OutputRefs),
            row.AcceptedRefs is null ? [] : Elements(row.AcceptedRefs),
            row.Error is null ? null : ErrorOf(row.Error),
            requirements,
            bugId);

    // One extra query only when the run pinned requirements; a version gone from the project is omitted.
    private async Task<IReadOnlyList<GenerationRequirementPinDto>> RequirementPinsAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> versionIds,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<AuthoringGenerationQuerySql.PinRow>(
            AuthoringGenerationQuerySql.RequirementPins,
            new { org_id = orgId, project_id = projectId, ids = versionIds.ToArray() },
            cancellationToken).ConfigureAwait(false);
        var byId = rows.ToDictionary(row => row.VersionId);
        var pins = new List<GenerationRequirementPinDto>(versionIds.Count);
        for (var index = 0; index < versionIds.Count; index++)
        {
            if (byId.TryGetValue(versionIds[index], out var pin))
            {
                pins.Add(new GenerationRequirementPinDto(
                    GenerationRequirementLabels.Label(index), pin.RequirementId, pin.VersionId, pin.VersionNo));
            }
        }

        return pins;
    }

    /// <summary>
    /// <c>short</c> when no live generation of the organization was queued before this one, <c>long</c> otherwise:
    /// one call starts at once, so a second live row waits behind it.
    /// </summary>
    private async Task<string> EtaClassAsync(Guid orgId, AuthoringGenerationQuerySql.DetailRow row, CancellationToken cancellationToken)
    {
        var ahead = await db.ScalarAsync<int>(
            AuthoringGenerationQuerySql.LiveAhead,
            new { org_id = orgId, created_at = row.CreatedAt, id = row.Id, bound = ShortWaitBound },
            cancellationToken).ConfigureAwait(false);
        return ahead < ShortWaitBound ? "short" : "long";
    }

    private static GenerationProgressDto ProgressOf(string json, string? etaClass)
    {
        using var document = JsonDocument.Parse(json);
        var stage = document.RootElement.TryGetProperty("stage", out var value) && value.ValueKind == JsonValueKind.String
            && GenerationVocabulary.Stages.Contains(value.GetString(), StringComparer.Ordinal)
            ? value.GetString()!
            : "queued";
        return new GenerationProgressDto(stage, etaClass);
    }

    private static GenerationErrorDto ErrorOf(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var code = root.TryGetProperty("code", out var codeValue) && codeValue.ValueKind == JsonValueKind.String
            ? codeValue.GetString()
            : null;
        var stage = root.TryGetProperty("stage", out var stageValue) && stageValue.ValueKind == JsonValueKind.String
            ? stageValue.GetString()
            : null;
        var retryable = root.TryGetProperty("retryable", out var retryValue) && retryValue.ValueKind == JsonValueKind.True;
        return new GenerationErrorDto(code, retryable, stage);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static IReadOnlyList<JsonElement> Elements(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? [.. document.RootElement.EnumerateArray().Select(element => element.Clone())]
            : [];
    }
}
