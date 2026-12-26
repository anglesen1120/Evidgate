using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Healing.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>What a create with the same body would cost and whether it would be accepted. Writes nothing.</summary>
/// <param name="Ask">The create body.</param>
/// <param name="RequestError">A shape error the route found in the body.</param>
internal sealed record EstimateGenerationQuery(GenerationAsk Ask, Error? RequestError = null)
    : IQuery<Result<GenerationEstimateResponse>>;

/// <summary>The quote of one generation request.</summary>
/// <param name="ModelTier">The routed model tier.</param>
/// <param name="CacheHit">Whether a stored answer serves the run instead of a call.</param>
/// <param name="CreditCostMicro">What the create would hold before its call; 0 on a cache hit.</param>
/// <param name="CreditsAvailableMicro">What the organization can still spend, or null without a credit account.</param>
/// <param name="CapBlocked">Whether the create would be refused for lack of credit.</param>
/// <param name="OptIn">The tenant's consent: <c>on</c>, <c>off</c>, <c>pending</c> or <c>unavailable</c>.</param>
/// <param name="OutputKind">The kind the run produces.</param>
/// <param name="OutputSchemaVersion">The schema its answer must satisfy.</param>
internal sealed record GenerationEstimateResponse(
    string ModelTier,
    bool CacheHit,
    long CreditCostMicro,
    long? CreditsAvailableMicro,
    bool CapBlocked,
    string OptIn,
    string OutputKind,
    string OutputSchemaVersion);

/// <summary>The closed values of <see cref="GenerationEstimateResponse.OptIn"/>.</summary>
internal static class GenerationOptInStates
{
    internal const string On = "on";
    internal const string Off = "off";
    internal const string Pending = "pending";
    internal const string Unavailable = "unavailable";
}

/// <summary>
/// Handler of <see cref="EstimateGenerationQuery"/>. It refuses what a create refuses, except a missing consent or
/// missing credit, which it answers.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's tenant context, for the project scope check.</param>
/// <param name="planner">The read steps shared with the create.</param>
/// <param name="gateway">The LLM gateway seam, for consent, the reserve amount and the balance.</param>
[Permission(Permissions.Authoring.Generate)]
internal sealed class EstimateGenerationQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    GenerationPlanner planner,
    IAuthoringLlmGateway gateway) : IQueryHandler<EstimateGenerationQuery, Result<GenerationEstimateResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<GenerationEstimateResponse>> Handle(
        EstimateGenerationQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(EstimateGenerationQuery));

        ArgumentNullException.ThrowIfNull(query);

        var projectId = query.Ask.ProjectId;
        if (AuthoringRules.Project(projectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<GenerationEstimateResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await AuthoringProjectProbe.MissingAsync(db, orgId, projectId, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Result.Failure<GenerationEstimateResponse>(missing);
        }

        if ((query.RequestError ?? GenerationPlanner.Validate(query.Ask)) is { } invalid)
        {
            return Result.Failure<GenerationEstimateResponse>(invalid);
        }

        var (prepared, error) = await planner.PrepareAsync(orgId, query.Ask, cancellationToken).ConfigureAwait(false);
        if (prepared is null)
        {
            return Result.Failure<GenerationEstimateResponse>(error!);
        }

        var optIn = await OptInAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (prepared.Refusal is { } refusal)
        {
            return Result.Failure<GenerationEstimateResponse>(refusal);
        }

        var quote = await planner.QuoteAsync(orgId, projectId, prepared, cancellationToken).ConfigureAwait(false);
        if (quote is null)
        {
            return Result.Failure<GenerationEstimateResponse>(GenerationErrors.Unavailable("routing_unconfigured"));
        }

        var cost = quote.CacheHit
            ? 0
            : gateway.CallReserveMicro(quote.Route.Model, prepared.InputChars, planner.MaxOutputTokens(prepared.Spec));
        var available = await gateway.AvailableCreditMicroAsync(orgId, cancellationToken).ConfigureAwait(false);
        return Result.Success(new GenerationEstimateResponse(
            quote.Route.Tier,
            quote.CacheHit,
            cost,
            available,
            CapBlocked: !quote.CacheHit && (available is null || available < cost),
            optIn,
            prepared.Spec.OutputKind,
            prepared.Spec.OutputSchemaVersion));
    }

    private async Task<string> OptInAsync(Guid projectId, CancellationToken cancellationToken) =>
        await gateway.CheckAccessAsync(projectId, cancellationToken).ConfigureAwait(false) switch
        {
            null => GenerationOptInStates.On,
            AuthoringLlmRefusal.NotOptedIn => await gateway.HasPendingOptInAsync(projectId, cancellationToken).ConfigureAwait(false)
                ? GenerationOptInStates.Pending
                : GenerationOptInStates.Off,
            _ => GenerationOptInStates.Unavailable,
        };
}
