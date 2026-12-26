using System.Globalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Contracts;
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
/// <param name="RunNote">A note for this run only, sent as data beside the role profile.</param>
/// <param name="RoleProfileSource">The source the caller named for the profile (<c>custom</c> or <c>seed</c>).</param>
/// <param name="ChecklistItemIds">The items test cases are asked for, or the item targets of a rebuild or translate.</param>
/// <param name="ManualCaseIds">The case targets of a rebuild or translate.</param>
/// <param name="TargetLanguage">The language a translate writes in.</param>
/// <param name="ConfirmEdited">A rebuild may replace a draft a person edited.</param>
/// <param name="RequirementIds">The requirements a checklist is generated from, beside or instead of the intake.</param>
/// <param name="BugId">The tracker bug a test-case run writes regression cases for.</param>
internal sealed record GenerationAsk(
    Guid ProjectId,
    string? Action,
    Guid? IntakeId,
    Guid? FeatureNodeId,
    Guid? RoleProfileId,
    int? RoleProfileVersionNo,
    string? RunNote,
    string? RoleProfileSource,
    IReadOnlyList<Guid>? ChecklistItemIds,
    IReadOnlyList<Guid>? ManualCaseIds = null,
    string? TargetLanguage = null,
    bool? ConfirmEdited = null,
    IReadOnlyList<Guid>? RequirementIds = null,
    Guid? BugId = null)
{
    /// <summary>The note is tenant text: it never appears in a diagnostic.</summary>
    public override string ToString() => $"GenerationAsk {{ ProjectId = {ProjectId}, Action = {Action} }}";

    /// <summary>The kind of the ids of a rebuild or translate.</summary>
    internal AuthoringEntityKind TargetKind =>
        ManualCaseIds is null ? AuthoringEntityKind.ChecklistItem : AuthoringEntityKind.ManualTestCase;

    /// <summary>The kind of draft the run writes.</summary>
    internal string OutputKind =>
        Action is GenerationActionSpec.TestCaseAction || ManualCaseIds is not null
            ? GenerationActionSpec.TestCaseAction
            : GenerationActionSpec.ChecklistAction;

    /// <summary>The rows a rebuild or translate names, with what is asked of them.</summary>
    internal GenerationTargetRequest Targets() => new(
        Action!, TargetKind, ManualCaseIds ?? ChecklistItemIds!, ConfirmEdited == true, TargetLanguage);
}

/// <summary>A request whose inputs resolve, before access and credit are asked.</summary>
/// <param name="Spec">The action.</param>
/// <param name="Source">The project data the run would send.</param>
/// <param name="Settings">The effective AI settings.</param>
/// <param name="Profile">The resolved role profile; null when the run takes none or it was refused.</param>
/// <param name="RunNote">The redacted run note, or null.</param>
/// <param name="Refusal">Why the profile or note cannot be used, answered after the access check.</param>
/// <param name="InputChars">The characters a quote of this run is sized from: every input it sends and its instructions.</param>
internal sealed record PreparedGeneration(
    GenerationActionSpec Spec,
    GenerationSource Source,
    AiSettingsView Settings,
    ResolvedProfile? Profile,
    string? RunNote,
    Error? Refusal,
    long InputChars)
{
    /// <summary>The reference stored on the generation row.</summary>
    internal string RoleProfileRefJson => (Profile?.Pin.ToJson() ?? RoleProfilePin.Unprofiled(Spec)).ToJsonString();

    /// <summary>The role part of the cache identity.</summary>
    internal string RoleProfileHash => Profile?.Pin.ContentHash ?? RoleProfilePin.UnprofiledHash(Spec);

    /// <summary>The note part of the cache identity.</summary>
    internal string RunNoteHash => GenerationCacheKey.HashRunNote(RunNote);

    /// <summary>The note is tenant text: it never appears in a diagnostic.</summary>
    public override string ToString() => $"PreparedGeneration {{ Action = {Spec.Action} }}";
}

/// <summary>Where a prepared request would run and whether its answer is already stored.</summary>
/// <param name="Route">The routed tier and model.</param>
/// <param name="CacheKey">The cache identity.</param>
/// <param name="CacheHit">Whether a usable answer is stored under it.</param>
internal sealed record GenerationQuote(GenerationRoute Route, string CacheKey, bool CacheHit);

/// <summary>
/// The read-only steps of a generation request, in one order for the create and the estimate routes, so the estimate
/// quotes what a create would do.
/// </summary>
internal sealed partial class GenerationPlanner(
    GenerationInputReader inputs,
    GenerationSourceReader sources,
    GenerationRouting routing,
    IPlatformSettings platformSettings,
    GenerationCache cache,
    IAuthoringLlmGateway gateway,
    Lazy<ContractSchemaSet> schemas,
    IPermissionEvaluator permissions,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
{
    /// <summary>The most items or cases one run names.</summary>
    internal const int MaxTargets = 10;

    /// <summary>The most requirements one checklist run names.</summary>
    internal const int MaxRequirements = 20;

    /// <summary>The longest run note, in code points, before and after redaction.</summary>
    internal const int MaxRunNoteCodePoints = 500;

    /// <summary>The output ceiling a run of <paramref name="spec"/> asks for, so a quote holds what the run will.</summary>
    internal int MaxOutputTokens(GenerationActionSpec spec) => routing.MaxOutputTokens(spec);

    /// <summary>The shape refusals that need no read.</summary>
    /// <param name="ask">The request.</param>
    internal static Error? Validate(GenerationAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        if (GenerationErrors.ActionError(ask.Action) is { } actionError)
        {
            return actionError;
        }

        if (SourceShape(ask) is { } sourceShape)
        {
            return sourceShape;
        }

        var target = ask.Action switch
        {
            GenerationActionSpec.ChecklistAction => ValidateChecklist(ask),
            GenerationActionSpec.TestCaseAction => ValidateTestCases(ask),
            _ => ValidateTargets(ask),
        };
        return target ?? ValidateProfileRef(ask) ?? ValidateRunNote(ask);
    }

    // A request without a reference takes the platform default; a partial one is refused.
    private static Error? ValidateProfileRef(GenerationAsk ask)
    {
        if (ask.RoleProfileId is null && ask.RoleProfileSource is null && ask.RoleProfileVersionNo is null)
        {
            return null;
        }

        if (ask.RoleProfileId is null || ask.RoleProfileId == Guid.Empty || string.IsNullOrWhiteSpace(ask.RoleProfileSource))
        {
            return GenerationErrors.Invalid("/role_profile_ref", "required", "a role profile reference needs an id and a source");
        }

        return ask.RoleProfileSource is RoleProfilePin.CustomSource or RoleProfilePin.SeedSource
            ? null
            : GenerationErrors.Invalid("/role_profile_ref", "invalid", "the profile source must be custom or seed");
    }

    private static Error? ValidateRunNote(GenerationAsk ask)
    {
        if (ask.RunNote is null)
        {
            return null;
        }

        if (ask.Action is GenerationActionSpec.TranslateAction)
        {
            return GenerationErrors.Invalid("/run_note", "not_supported", "a translation takes no run note");
        }

        if (PreparedNote(ask) is not { } note)
        {
            return null;
        }

        if (RoleProfileText.CountCodePoints(note) > MaxRunNoteCodePoints)
        {
            return NoteTooLong();
        }

        if (!RoleProfileText.IsClean(note, allowLineBreaks: true))
        {
            return GenerationErrors.Invalid("/run_note", "invalid_text", "the run note holds control or invisible characters");
        }

        // The note is kept only with the run's role profile record.
        return ask.RoleProfileId is null
            ? GenerationErrors.Invalid("/run_note", "role_profile_required", "a run note needs a role profile reference")
            : null;
    }

    // Composed and trimmed, as it is counted, stored and sent; a blank note is no note.
    private static string? PreparedNote(GenerationAsk ask) =>
        ask.RunNote is null || RoleProfileText.Prepare(ask.RunNote) is not { Length: > 0 } note ? null : note;

    private static Error NoteTooLong() =>
        GenerationErrors.Invalid("/run_note", "too_long", "the run note exceeds its length limit");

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

        var baseSpec = GenerationActionSpec.For(ask.Action, ask.OutputKind)!;
        if (await UnreadableSourceErrorAsync(ask, cancellationToken).ConfigureAwait(false) is { } unreadable)
        {
            return (null, unreadable);
        }

        var (source, sourceError) = await ReadSourceAsync(orgId, ask, baseSpec, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return (null, sourceError);
        }

        var spec = baseSpec.For(source);

        var settings = await inputs.EffectiveSettingsAsync(orgId, ask.ProjectId, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return (null, AuthoringRules.ProjectNotFound);
        }

        if (ask.TargetLanguage is { } language && !settings.Settings.Languages.Contains(language, StringComparer.Ordinal))
        {
            return (null, GenerationErrors.Invalid(
                "/target_language", "language_not_enabled", "the language is not enabled in the project's AI settings"));
        }

        var (profile, refusal) = await ResolveProfileAsync(orgId, ask, spec, cancellationToken).ConfigureAwait(false);
        var note = PreparedNote(ask);
        var profileText = profile is null ? null : GenerationEnvelopeBuilder.PromptText(profile.Document.ToJson());
        var envelope = GenerationEnvelopeBuilder.Build(
            source, GenerationEnvelopeBuilder.PromptText(settings.Settings.ToJson()), profileText, note);
        if (!GenerationEnvelopeBuilder.Fits(envelope))
        {
            return (null, GenerationErrors.Invalid(spec.InputPath, "input_too_large", "the input exceeds the generation size limit"));
        }

        if (spec.IsTargeted && refusal is null && MaskedTarget(ask, source) is { } masked)
        {
            return (null, masked);
        }

        var (redactedNote, textRefusal) = refusal is null ? ScreenRoleText(profile, profileText, note) : (null, null);
        var inputChars = envelope.Inputs.Sum(input => (long)input.Text.Length) + spec.Instructions.Length;
        return (new PreparedGeneration(spec, source, settings, profile, redactedNote, refusal ?? textRefusal, inputChars), null);
    }

    // A translation takes no profile, and a request that names none runs on the platform prompt alone.
    private async Task<(ResolvedProfile? Profile, Error? Refusal)> ResolveProfileAsync(
        Guid orgId,
        GenerationAsk ask,
        GenerationActionSpec spec,
        CancellationToken cancellationToken)
    {
        if (ask.RoleProfileId is not { } profileId || ask.Action is GenerationActionSpec.TranslateAction)
        {
            return (null, null);
        }

        var (profile, refusal) = await inputs.ResolveProfileAsync(
            orgId, ask.ProjectId, profileId, ask.RoleProfileVersionNo, spec.OutputKind, cancellationToken)
            .ConfigureAwait(false);
        return (profile, refusal ?? GenerationErrors.ProfileSourceMismatch(ask.RoleProfileSource, profile?.Pin));
    }

    // Role text and the note go to the provider: a secret or anything redaction cannot mask stops the run here, before
    // credit is asked. Only the masked note leaves this method.
    private (string? RedactedNote, Error? Refusal) ScreenRoleText(
        ResolvedProfile? profile, string? profileText, string? note)
    {
        if (profile is { Document: var document })
        {
            string[] texts = [document.Name, document.Description, document.StyleInstructions];
            if (texts.Any(SecretShape.ModelTextLooksSecret))
            {
                return (null, SecretDetected("/role_profile_ref"));
            }

            if (gateway.Redact(profileText!).Blocked)
            {
                return (null, RedactionBlocked("/role_profile_ref"));
            }
        }

        if (note is null)
        {
            return (null, null);
        }

        if (SecretShape.ModelTextLooksSecret(note))
        {
            return (null, SecretDetected("/run_note"));
        }

        var redacted = gateway.Redact(note);
        if (redacted.Blocked)
        {
            return (null, RedactionBlocked("/run_note"));
        }

        // A placeholder can be longer than what it masks, and the note is never cut.
        return RoleProfileText.CountCodePoints(redacted.Text) > MaxRunNoteCodePoints
            ? (null, NoteTooLong())
            : (redacted.Text, null);
    }

    private static Error SecretDetected(string path) =>
        GenerationErrors.Invalid(path, "secret_value_detected", "the text looks like it holds a secret");

    private static Error RedactionBlocked(string path) =>
        GenerationErrors.Invalid(path, "redaction_blocked", "the text holds a value that cannot be masked before it is sent");

    /// <summary>
    /// Routes a prepared request and looks its key up; null when the routing configuration is missing or the published
    /// AI settings cannot be read.
    /// </summary>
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

        var (spec, source, settings, _, _, _, _) = prepared;
        var ai = await platformSettings.RequireFreshAsync(AiSettingsContract.Group, cancellationToken)
            .ConfigureAwait(false);
        if (ai is null)
        {
            return null;
        }

        // Until a publish these are the deployment's baseline, which names the provider's default where nobody named one.
        var published = new GenerationModels(
            ai.GetString(AiSettingsContract.SmallModel), ai.GetString(AiSettingsContract.LargeModel));
        if (routing.Resolve(spec.Action, source.InputCodePoints, source.ScopeItems, published) is not { } route)
        {
            return null;
        }

        var cacheKey = GenerationCacheKey.Compute(
            orgId,
            projectId,
            new GenerationCacheKeyParts(
                source.InputHash,
                settings.ContentHash,
                prepared.RoleProfileHash,
                prepared.RunNoteHash,
                spec.Action,
                spec.OutputKind,
                spec.OutputSchemaVersion,
                spec.PromptVersion,
                route.Model,
                gateway.RedactionVersion));
        // A rebuild asks for a new attempt, so a stored answer never serves it.
        if (string.Equals(spec.Action, GenerationActionSpec.RebuildAction, StringComparison.Ordinal))
        {
            return new GenerationQuote(route, cacheKey, CacheHit: false);
        }

        var stored = await cache.FindAsync(
            orgId,
            projectId,
            cacheKey,
            spec.OutputSchemaVersion,
            content => GenerationOutput.Parse(
                spec,
                schemas.Value,
                content,
                source.ChecklistItemIds,
                source.Targets,
                settings.Settings.PriorityCriteria) is not null,
            cancellationToken).ConfigureAwait(false);

        return new GenerationQuote(route, cacheKey, stored is not null);
    }

    // A value masked before the send never reaches the model, so neither a rebuild nor a translation could keep it.
    private Error? MaskedTarget(GenerationAsk ask, GenerationSource source)
    {
        var isCase = ask.ManualCaseIds is not null;
        var ids = (ask.ManualCaseIds ?? ask.ChecklistItemIds!).ToList();
        foreach (var target in source.Targets)
        {
            if (gateway.WouldMask(target.OwnText))
            {
                var at = ids.IndexOf(target.Id);
                return GenerationErrors.Invalid(
                    string.Create(CultureInfo.InvariantCulture, $"{(isCase ? "/manual_case_ids" : "/checklist_item_ids")}/{at}"),
                    "masked_value",
                    "the row holds a value that is masked before it is sent, so it cannot be rebuilt or translated");
            }
        }

        return null;
    }

    private Task<(GenerationSource? Source, Error? Error)> ReadSourceAsync(
        Guid orgId,
        GenerationAsk ask,
        GenerationActionSpec spec,
        CancellationToken cancellationToken)
    {
        if (spec.IsTargeted)
        {
            return sources.TargetsAsync(orgId, ask.ProjectId, ask.Targets(), ask.FeatureNodeId, cancellationToken);
        }

        if (string.Equals(spec.Action, GenerationActionSpec.TestCaseAction, StringComparison.Ordinal))
        {
            return ask.BugId is { } bugId
                ? sources.BugAsync(orgId, ask.ProjectId, bugId, ask.ChecklistItemIds![0], ask.FeatureNodeId, cancellationToken)
                : sources.TestCasesAsync(orgId, ask.ProjectId, ask.ChecklistItemIds!, ask.FeatureNodeId, cancellationToken);
        }

        return ask.RequirementIds is { } requirementIds
            ? sources.ChecklistWithRequirementsAsync(
                orgId, ask.ProjectId, IntakeRef(ask), requirementIds, ask.FeatureNodeId, cancellationToken)
            : sources.ChecklistAsync(orgId, ask.ProjectId, IntakeRef(ask)!.Value, ask.FeatureNodeId, cancellationToken);
    }

    // One kind of id per request; a translate also names its language.
    private static Error? ValidateTargets(GenerationAsk ask)
    {
        if (ask.ChecklistItemIds is not null && ask.ManualCaseIds is not null)
        {
            return GenerationErrors.Invalid("/manual_case_ids", "mixed_kinds", "one run names items or cases, not both");
        }

        var error = ask.ManualCaseIds is null
            ? ValidateIds("/checklist_item_ids", ask.ChecklistItemIds)
            : ValidateIds("/manual_case_ids", ask.ManualCaseIds);
        if (error is not null)
        {
            return error;
        }

        return ask.Action is GenerationActionSpec.TranslateAction && string.IsNullOrWhiteSpace(ask.TargetLanguage)
            ? GenerationErrors.Invalid("/target_language", "required", "a target language is required")
            : null;
    }

    private static Error? ValidateIds(string path, IReadOnlyList<Guid>? ids)
    {
        if (ids is not { Count: > 0 })
        {
            return GenerationErrors.Invalid(path, "required", "at least one id is required");
        }

        if (ids.Count > MaxTargets)
        {
            return GenerationErrors.Invalid(path, "too_many_items", "one run covers at most 10 items or cases");
        }

        return ids.Distinct().Count() == ids.Count
            ? null
            : GenerationErrors.Invalid(path, "duplicate", "an id is named twice");
    }
}
