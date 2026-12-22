using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>What a caller asks to generate: the body the create and estimate routes share.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Action">The requested generation action.</param>
/// <param name="IntakeId">The ready intake a checklist is generated from.</param>
/// <param name="FeatureNodeId">An optional target node.</param>
/// <param name="RoleProfileId">The custom role profile or seed template id.</param>
/// <param name="RoleProfileVersionNo">The requested profile version, or null for the current one.</param>
/// <param name="RunNote">A caller note; refused in this release.</param>
/// <param name="RoleProfileSource">The source the caller named for the profile (<c>custom</c> or <c>seed</c>).</param>
/// <param name="ChecklistItemIds">The items test cases are asked for.</param>
internal sealed record GenerationAsk(
    Guid ProjectId,
    string? Action,
    Guid? IntakeId,
    Guid? FeatureNodeId,
    Guid? RoleProfileId,
    int? RoleProfileVersionNo,
    string? RunNote,
    string? RoleProfileSource,
    IReadOnlyList<Guid>? ChecklistItemIds);

/// <summary>A request whose inputs resolve, before access and credit are asked.</summary>
/// <param name="Spec">The action.</param>
/// <param name="Source">The project data the run would send.</param>
/// <param name="Settings">The effective AI settings.</param>
/// <param name="Profile">The resolved role profile, or null when it was refused.</param>
/// <param name="ProfileRefusal">Why the profile cannot be used, answered after the access check.</param>
internal sealed record PreparedGeneration(
    GenerationActionSpec Spec,
    GenerationSource Source,
    AiSettingsView Settings,
    ResolvedProfile? Profile,
    Error? ProfileRefusal);

/// <summary>Where a prepared request would run and whether its answer is already stored.</summary>
/// <param name="Route">The routed tier and model.</param>
/// <param name="CacheKey">The cache identity.</param>
/// <param name="CacheHit">Whether a usable answer is stored under it.</param>
internal sealed record GenerationQuote(GenerationRoute Route, string CacheKey, bool CacheHit);

/// <summary>
/// The read-only steps of a generation request, in one order for the create and the estimate routes, so the estimate
/// quotes what a create would do.
/// </summary>
internal sealed class GenerationPlanner(
    GenerationInputReader inputs,
    GenerationSourceReader sources,
    GenerationRouting routing,
    GenerationCache cache,
    Lazy<ContractSchemaSet> schemas)
{
    /// <summary>The most checklist items one test-case run covers.</summary>
    internal const int MaxChecklistItems = 10;

    /// <summary>The shape refusals that need no read.</summary>
    /// <param name="ask">The request.</param>
    internal static Error? Validate(GenerationAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        if (GenerationErrors.ActionError(ask.Action) is { } actionError)
        {
            return actionError;
        }

        if (ask.RunNote is not null)
        {
            return GenerationErrors.Invalid("/run_note", "not_supported", "a run note is not supported");
        }

        var target = string.Equals(ask.Action, GenerationActionSpec.TestCaseAction, StringComparison.Ordinal)
            ? ValidateItemIds(ask)
            : ValidateIntake(ask);
        if (target is not null)
        {
            return target;
        }

        if (ask.RoleProfileId is null || ask.RoleProfileId == Guid.Empty || string.IsNullOrWhiteSpace(ask.RoleProfileSource))
        {
            return GenerationErrors.Invalid("/role_profile_ref", "required", "a role profile reference is required");
        }

        return ask.RoleProfileSource is RoleProfilePin.CustomSource or RoleProfilePin.SeedSource
            ? null
            : GenerationErrors.Invalid("/role_profile_ref", "invalid", "the profile source must be custom or seed");
    }

    /// <summary>Reads the inputs, settings and role profile of a validated request.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="ask">A request that passed <see cref="Validate"/>.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<(PreparedGeneration? Prepared, Error? Error)> PrepareAsync(
        Guid orgId,
        GenerationAsk ask,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var spec = GenerationActionSpec.For(ask.Action)!;
        var (source, sourceError) = string.Equals(spec.Action, GenerationActionSpec.TestCaseAction, StringComparison.Ordinal)
            ? await sources.TestCasesAsync(orgId, ask.ProjectId, ask.ChecklistItemIds!, ask.FeatureNodeId, cancellationToken)
                .ConfigureAwait(false)
            : await sources.ChecklistAsync(orgId, ask.ProjectId, ask.IntakeId!.Value, ask.FeatureNodeId, cancellationToken)
                .ConfigureAwait(false);
        if (source is null)
        {
            return (null, sourceError);
        }

        var settings = await inputs.EffectiveSettingsAsync(orgId, ask.ProjectId, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return (null, AuthoringRules.ProjectNotFound);
        }

        var (profile, refusal) = await inputs.ResolveProfileAsync(
            orgId, ask.ProjectId, ask.RoleProfileId!.Value, ask.RoleProfileVersionNo, spec.OutputKind, cancellationToken)
            .ConfigureAwait(false);
        if (!Fits(source, settings, profile))
        {
            return (null, GenerationErrors.Invalid(spec.InputPath, "input_too_large", "the input exceeds the generation size limit"));
        }

        return (new PreparedGeneration(
            spec,
            source,
            settings,
            profile,
            refusal ?? GenerationErrors.ProfileSourceMismatch(ask.RoleProfileSource, profile?.Pin)), null);
    }

    /// <summary>Routes a prepared request and looks its key up; null when the routing configuration is missing.</summary>
    /// <param name="orgId">The organization of the open scope.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="prepared">A request with a resolved profile.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<GenerationQuote?> QuoteAsync(
        Guid orgId,
        Guid projectId,
        PreparedGeneration prepared,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        var (spec, source, settings, profile, _) = prepared;
        if (routing.Resolve(spec.Action, source.InputCodePoints, source.ScopeItems) is not { } route)
        {
            return null;
        }

        var cacheKey = GenerationCacheKey.Compute(
            orgId,
            projectId,
            new GenerationCacheKeyParts(
                source.InputHash,
                settings.ContentHash,
                profile!.Pin.ContentHash,
                GenerationCacheKey.NoRunNoteHash,
                spec.Action,
                spec.OutputKind,
                spec.OutputSchemaVersion,
                spec.PromptVersion,
                route.Model));
        var stored = await cache.FindAsync(
            orgId,
            projectId,
            cacheKey,
            spec.OutputSchemaVersion,
            content => GenerationOutput.Parse(
                spec.Action, schemas.Value, content, source.ChecklistItemIds, settings.Settings.PriorityCriteria) is not null,
            cancellationToken).ConfigureAwait(false);

        return new GenerationQuote(route, cacheKey, stored is not null);
    }

    private static Error? ValidateIntake(GenerationAsk ask) =>
        ask.IntakeId is null || ask.IntakeId == Guid.Empty
            ? GenerationErrors.Invalid("/intake_id", "required", "an intake id is required")
            : null;

    private static Error? ValidateItemIds(GenerationAsk ask)
    {
        const string path = "/checklist_item_ids";

        if (ask.ChecklistItemIds is not { Count: > 0 } ids)
        {
            return GenerationErrors.Invalid(path, "required", "at least one checklist item is required");
        }

        if (ids.Count > MaxChecklistItems)
        {
            return GenerationErrors.Invalid(path, "too_many_items", "one run covers at most 10 checklist items");
        }

        return ids.Distinct().Count() == ids.Count
            ? null
            : GenerationErrors.Invalid(path, "duplicate", "a checklist item is named twice");
    }

    private static bool Fits(GenerationSource source, AiSettingsView settings, ResolvedProfile? profile)
    {
        // Without a profile only the records can be measured; its refusal is answered later.
        if (profile is null)
        {
            return source.Records.Sum(record => (long)record.Text.Length) <= AuthoringLlmLimits.MaxTotalChars;
        }

        return GenerationEnvelopeBuilder.Fits(GenerationEnvelopeBuilder.Build(
            source,
            GenerationEnvelopeBuilder.PromptText(settings.Settings.ToJson()),
            GenerationEnvelopeBuilder.PromptText(profile.Document.ToJson())));
    }
}
