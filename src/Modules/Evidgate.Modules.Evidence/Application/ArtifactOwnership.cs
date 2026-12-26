namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// Who may finish a pending upload: only the ingest token that minted it. The completion endpoint and the writer
/// command apply this one rule, so a token of the same project cannot complete or reject another producer's artifact.
/// </summary>
internal static class ArtifactOwnership
{
    /// <summary>
    /// True when <paramref name="caller"/> may complete or reject an artifact owned by <paramref name="owner"/>.
    /// A null owner is a row minted before ownership was recorded: it keeps the earlier rule (any caller already
    /// authorized for the project), because nothing expires a pending upload that could be stranded otherwise.
    /// </summary>
    /// <param name="owner">The row's recorded owner, or null for such a row.</param>
    /// <param name="caller">The caller's stable ingest-token id; null for a principal without one.</param>
    public static bool Permits(string? owner, string? caller) =>
        owner is null || string.Equals(owner, caller, StringComparison.Ordinal);

    /// <summary>
    /// The owner a member's upload is recorded under: <c>user:&lt;userId&gt;</c> in the one owner column the
    /// ingest tokens also use, so a token and a member can never complete each other's upload.
    /// </summary>
    /// <param name="userId">The signed-in member's user id.</param>
    public static string InputOwner(Guid userId) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture, $"user:{userId:D}");

    /// <summary>
    /// The identity a generated script's file is recorded under and completed by: the member, or else the API
    /// token's credential id. Null for a caller with neither.
    /// </summary>
    /// <param name="userId">The signed-in member's user id, or null when the caller is not a member.</param>
    /// <param name="credentialId">The caller's credential id.</param>
    public static string? ScriptOwner(Guid? userId, string? credentialId) =>
        userId is { } id ? InputOwner(id) : credentialId;

    /// <summary>
    /// True when <paramref name="caller"/> is the member who asked for an input upload URL. An input row always
    /// carries its owner, so a missing owner or a caller without a user id is refused.
    /// </summary>
    /// <param name="owner">The row's recorded owner.</param>
    /// <param name="caller">The signed-in member's user id, or null when the caller is not a member.</param>
    public static bool PermitsInput(string? owner, Guid? caller) =>
        owner is not null
        && caller is { } userId
        && string.Equals(owner, InputOwner(userId), StringComparison.Ordinal);
}
