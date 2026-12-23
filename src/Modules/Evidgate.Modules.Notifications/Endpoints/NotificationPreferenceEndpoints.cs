using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Notifications.Application;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Notifications.Endpoints;

/// <summary>
/// <c>GET</c> and <c>PUT /v1/orgs/{o}/notification-preferences</c>: the organisation's optional mail preference and
/// its <c>ETag</c>, and the write under <c>If-Match</c>. The body is a closed object; other categories are 422, a
/// stale tag is 412, and an organisation the caller is not acting in is refused 403. Authorization, the tenant transaction and the envelope
/// stay the pipeline's and the host's.
/// </summary>
internal static class NotificationPreferenceEndpoints
{
    /// <summary>The body cap of the one-category preference body.</summary>
    internal const int MaxBodyBytes = 32 * 1024;

    private static readonly string[] RootMembers = ["category", "enabled"];

    /// <summary>Maps the routes onto a new <c>/v1</c> group the host attaches its two filters to.</summary>
    /// <param name="routes">The host's endpoint routes.</param>
    internal static RouteGroupBuilder MapNotificationPreferenceEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("notifications");

        group.MapGet("/orgs/{o}/notification-preferences", GetAsync)
            .Produces<NotificationPreferenceView>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("The organization's optional mail preferences and their version ETag");

        group.MapPut("/orgs/{o}/notification-preferences", SaveAsync)
            .WithJsonBodyLimit()
            .Produces<NotificationPreferenceView>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Change one optional mail preference under If-Match");

        return group;
    }

    private static async Task<Result<NotificationPreferenceView>> GetAsync(
        Guid o,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        var result = await mediator.Send(new GetNotificationPreferencesQuery(o), cancellationToken)
            .ConfigureAwait(false);

        if (result.IsSuccess && result.Value is { } view)
        {
            SetVersionETag(context, view.Version);
        }

        return result;
    }

    private static async Task<Result<NotificationPreferenceView>> SaveAsync(
        Guid o,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Authentication and tenant resolution precede even the If-Match refusal.
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        if (IfMatchError(context.Request, out var version) is { } tagError)
        {
            return Result.Failure<NotificationPreferenceView>(tagError);
        }

        var (request, bodyError) = await ReadBodyAsync(context, cancellationToken).ConfigureAwait(false);
        if (bodyError is not null || request is null)
        {
            return Result.Failure<NotificationPreferenceView>(bodyError!);
        }

        var result = await mediator.Send(
            new SaveNotificationPreferenceCommand(o, request.Category, request.Enabled, version),
            cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess && result.Value is { } view)
        {
            SetVersionETag(context, view.Version);
        }

        return result;
    }

    /// <summary>
    /// Reads the closed body <c>{"category": "...", "enabled": bool}</c>. Every shape fault is a 422 with its
    /// member path, never a partial apply.
    /// </summary>
    private static async Task<(NotificationPreferenceBody? Body, Error? Error)> ReadBodyAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength > MaxBodyBytes)
        {
            return (null, TooLarge());
        }

        var bytes = await BoundedStreamBody
            .ReadBytesAsync(context.Request.Body, MaxBodyBytes, cancellationToken, context.Request.ContentLength)
            .ConfigureAwait(false);
        if (bytes is null)
        {
            return (null, TooLarge());
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return (null, Refuse([new ErrorDetail("/", "invalid_json")]));
        }

        using (document)
        {
            if (UnstorableJsonText.HasUnpairedSurrogate(document.RootElement))
            {
                return (null, Refuse([new ErrorDetail("/", "invalid_json")]));
            }

            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                return (null, Refuse([new ErrorDetail("/", "invalid")]));
            }

            var details = new List<ErrorDetail>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in root.EnumerateObject())
            {
                if (!RootMembers.Contains(member.Name, StringComparer.Ordinal))
                {
                    details.Add(new ErrorDetail("/" + EscapePointer(member.Name), "unknown_field"));
                    continue;
                }

                if (!seen.Add(member.Name))
                {
                    details.Add(new ErrorDetail("/" + member.Name, "duplicate_field"));
                }
            }

            if (details.Count > 0)
            {
                return (null, Refuse(details));
            }

            if (!root.TryGetProperty("category", out var category)
                || category.ValueKind is not JsonValueKind.String
                || string.IsNullOrWhiteSpace(category.GetString()))
            {
                details.Add(new ErrorDetail("/category", category.ValueKind == JsonValueKind.Undefined ? "required" : "invalid"));
            }

            if (!root.TryGetProperty("enabled", out var enabled)
                || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                details.Add(new ErrorDetail("/enabled", enabled.ValueKind == JsonValueKind.Undefined ? "required" : "invalid"));
            }

            if (details.Count > 0)
            {
                return (null, Refuse(details));
            }

            return (new NotificationPreferenceBody(category.GetString()!, enabled.GetBoolean()), null);
        }
    }

    /// <summary>
    /// Parses <c>If-Match</c> into the version the caller read: <c>"0"</c> before the first save, a positive number
    /// after it. Absent is <c>required</c>; anything else is <c>invalid</c>, both 422 before any row is read.
    /// </summary>
    private static Error? IfMatchError(HttpRequest request, out int version)
    {
        version = 0;

        if (request.Headers.IfMatch.Count == 0)
        {
            return Error.Invalid(
                "If-Match is required: send the ETag of the preferences you read",
                [new ErrorDetail("/If-Match", "required")]);
        }

        var value = request.Headers.IfMatch.ToString().Trim();
        if (value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..].TrimStart();
        }

        value = value.Trim('"');

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version >= 0
            ? null
            : Error.Invalid(
                "If-Match must be the ETag this endpoint issued: the preferences version",
                [new ErrorDetail("/If-Match", "invalid")]);
    }

    private static void SetVersionETag(HttpContext context, int version) =>
        context.Response.Headers.ETag = string.Create(CultureInfo.InvariantCulture, $"\"{version}\"");

    private static Error Refuse(IReadOnlyList<ErrorDetail> details) =>
        Error.Invalid("the notification preference request is not valid", details);

    private static Error TooLarge() =>
        new(ApiErrorCode.PayloadTooLarge, "the request body is too large", StatusCodes.Status413PayloadTooLarge);

    private static string EscapePointer(string name) =>
        name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}

/// <summary>One parsed preference save: the category to change and whether its mail is wanted.</summary>
internal sealed record NotificationPreferenceBody(string Category, bool Enabled);
