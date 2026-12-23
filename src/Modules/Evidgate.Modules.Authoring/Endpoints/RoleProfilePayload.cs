using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The edge reading of the two role profile write routes: the 32 KiB body cap, the closed member sets, the
/// <c>If-Match</c> version tag and the optional <c>clone_seed</c> object. Member values are the command's.
/// </summary>
internal static class RoleProfilePayload
{
    /// <summary>The body cap of a role profile write.</summary>
    internal const int MaxBodyBytes = 32 * 1024;

    private static readonly string[] CreateMembers = ["content", "clone_seed", "reason"];

    private static readonly string[] SaveMembers = ["content", "retired", "reason"];

    private static readonly string[] CloneSeedMembers = ["id", "seed_version"];

    /// <summary>
    /// Reads one create request: either the content document or a clone seed, plus the optional reason.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>The request, or the 413/422 the caller returns unchanged.</returns>
    internal static async Task<(CreateRoleProfileRequest? Request, Error? Error)> ReadCreateAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var (body, bodyError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);

        if (bodyError is not null)
        {
            return (null, bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, CreateMembers, "role profile create") is { } unknown)
        {
            return (null, unknown);
        }

        JsonElement? content = null;
        if (body.TryGetProperty("content", out var contentMember) && contentMember.ValueKind is not JsonValueKind.Null)
        {
            if (contentMember.ValueKind is not JsonValueKind.Object)
            {
                return (null, Refuse("/content", "invalid"));
            }

            content = contentMember;
        }

        var (cloneSeedId, cloneSeedVersion, cloneError) = ReadCloneSeed(body);
        if (cloneError is not null)
        {
            return (null, cloneError);
        }

        var (reason, reasonError) = ReadReason(body);
        if (reasonError is not null)
        {
            return (null, reasonError);
        }

        return (new CreateRoleProfileRequest(content, cloneSeedId, cloneSeedVersion, reason), null);
    }

    /// <summary>
    /// Reads one save request: the required content document, the required <c>retired</c> flag, the optional
    /// reason and the <c>If-Match</c> version tag.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>The request, or the 413/422 the caller returns unchanged.</returns>
    internal static async Task<(SaveRoleProfileRequest? Request, Error? Error)> ReadSaveAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        if (AuthoringEndpointSupport.IfMatchVersion(context, out var version) is { } tagError)
        {
            return (null, tagError);
        }

        var (body, bodyError) = await AuthoringEndpointSupport
            .ReadBodyAsync(context, MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);

        if (bodyError is not null)
        {
            return (null, bodyError);
        }

        if (AuthoringEndpointSupport.UnknownMembers(body, SaveMembers, "role profile save") is { } unknown)
        {
            return (null, unknown);
        }

        if (!body.TryGetProperty("content", out var content))
        {
            return (null, Refuse("/content", "required"));
        }

        if (content.ValueKind is not JsonValueKind.Object)
        {
            return (null, Refuse("/content", "invalid"));
        }

        if (!body.TryGetProperty("retired", out var retired))
        {
            return (null, Refuse("/retired", "required"));
        }

        if (retired.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return (null, Refuse("/retired", "invalid"));
        }

        var (reason, reasonError) = ReadReason(body);
        if (reasonError is not null)
        {
            return (null, reasonError);
        }

        return (new SaveRoleProfileRequest(content, retired.GetBoolean(), reason, version), null);
    }

    private static (Guid? Id, int? Version, Error? Error) ReadCloneSeed(JsonElement body)
    {
        if (!body.TryGetProperty("clone_seed", out var clone) || clone.ValueKind is JsonValueKind.Null)
        {
            return (null, null, null);
        }

        if (clone.ValueKind is not JsonValueKind.Object)
        {
            return (null, null, Refuse("/clone_seed", "invalid"));
        }

        if (AuthoringEndpointSupport.UnknownMembers(
                clone,
                CloneSeedMembers,
                "role profile clone seed",
                "/clone_seed/") is { } unknown)
        {
            return (null, null, unknown);
        }

        if (!clone.TryGetProperty("id", out var idMember))
        {
            return (null, null, Refuse("/clone_seed/id", "required"));
        }

        if (idMember.ValueKind is not JsonValueKind.String
            || !AuthoringEndpointSupport.TryParseGuid(idMember.GetString(), out var id)
            || id == Guid.Empty)
        {
            return (null, null, Refuse("/clone_seed/id", "invalid"));
        }

        if (!clone.TryGetProperty("seed_version", out var versionMember))
        {
            return (null, null, Refuse("/clone_seed/seed_version", "required"));
        }

        if (versionMember.ValueKind is not JsonValueKind.Number
            || !versionMember.TryGetInt32(out var seedVersion)
            || seedVersion < 1)
        {
            return (null, null, Refuse("/clone_seed/seed_version", "invalid"));
        }

        return (id, seedVersion, null);
    }

    private static (string? Reason, Error? Error) ReadReason(JsonElement body)
    {
        if (!body.TryGetProperty("reason", out var reason) || reason.ValueKind is JsonValueKind.Null)
        {
            return (null, null);
        }

        return reason.ValueKind is JsonValueKind.String
            ? (reason.GetString(), null)
            : (null, Refuse("/reason", "invalid"));
    }

    private static Error Refuse(string path, string reason) =>
        Error.Invalid("the role profile request is not valid", [new ErrorDetail(path, reason)]);
}

/// <summary>One parsed create request.</summary>
/// <param name="Content">The <c>content</c> member, or null.</param>
/// <param name="CloneSeedId">The seed template id, or null.</param>
/// <param name="CloneSeedVersion">The seed template version, or null.</param>
/// <param name="Reason">The reason, or null.</param>
internal sealed record CreateRoleProfileRequest(
    JsonElement? Content,
    Guid? CloneSeedId,
    int? CloneSeedVersion,
    string? Reason);

/// <summary>One parsed save request, with the version its <c>If-Match</c> named.</summary>
/// <param name="Content">The content document.</param>
/// <param name="Retired">Whether the new version is retired.</param>
/// <param name="Reason">The reason, or null.</param>
/// <param name="IfMatchVersion">The version the <c>If-Match</c> header named.</param>
internal sealed record SaveRoleProfileRequest(
    JsonElement Content,
    bool Retired,
    string? Reason,
    int IfMatchVersion);
