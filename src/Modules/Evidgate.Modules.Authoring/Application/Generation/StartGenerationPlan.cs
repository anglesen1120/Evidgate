namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>What the start writes into the queued row.</summary>
/// <param name="Id">The new generation id.</param>
/// <param name="IntakeIdsJson">The intake ids array as JSON.</param>
/// <param name="InputRefsJson">The input references as JSON.</param>
/// <param name="InputHash">The digest of the inputs.</param>
/// <param name="CacheKey">The cache identity.</param>
/// <param name="SettingsRefJson">The pinned settings snapshot as JSON.</param>
/// <param name="ProfileRefJson">The pinned role profile snapshot as JSON.</param>
/// <param name="Route">The routed tier and model.</param>
/// <param name="NodeId">The target node.</param>
/// <param name="IntakeId">The intake.</param>
/// <param name="TextHash">The digest of the intake text.</param>
internal sealed record StartGenerationPlan(
    Guid Id,
    string IntakeIdsJson,
    string InputRefsJson,
    string InputHash,
    string CacheKey,
    string SettingsRefJson,
    string ProfileRefJson,
    GenerationRoute Route,
    Guid NodeId,
    Guid IntakeId,
    string TextHash);
