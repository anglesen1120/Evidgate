using System.Text.Json.Serialization;

namespace Evidgate.Modules.Evidence.Endpoints;

/// <summary>One page of a run's stored files, newest first.</summary>
/// <param name="Items">The files of the page.</param>
/// <param name="NextCursor">The last returned position when another page exists.</param>
public sealed record RunArtifactPage(
    [property: JsonPropertyName("items")] RunArtifact[] Items,
    [property: JsonPropertyName("next_cursor")] string? NextCursor);

/// <summary>One stored file of a run, without anything that locates its bytes.</summary>
/// <param name="ArtifactId">The id the metadata and download routes take.</param>
/// <param name="Kind">The artifact kind.</param>
/// <param name="MediaType">The stored media type.</param>
/// <param name="Bytes">The stored length, or null when the content is gated.</param>
/// <param name="State">The lifecycle state.</param>
/// <param name="Sensitivity">The effective classification.</param>
/// <param name="ContentGated">True when the caller may not read the content.</param>
/// <param name="ExecutionKey">The execution the file belongs to.</param>
/// <param name="AttemptNo">The attempt of that execution.</param>
/// <param name="CreatedAt">When the row was created.</param>
/// <param name="View">The page the file can open in on this deployment, or null.</param>
/// <param name="UnavailableReason">Why the file offers no action, or null when it does.</param>
public sealed record RunArtifact(
    [property: JsonPropertyName("artifact_id")] Guid ArtifactId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("bytes")] long? Bytes,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("sensitivity")] string Sensitivity,
    [property: JsonPropertyName("content_gated")] bool ContentGated,
    [property: JsonPropertyName("execution_key")] string? ExecutionKey,
    [property: JsonPropertyName("attempt_no")] int? AttemptNo,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("view")] string? View,
    [property: JsonPropertyName("unavailable_reason")] string? UnavailableReason);
