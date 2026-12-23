using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Identity.Endpoints;
using Evidgate.Modules.Identity.Operators.Settings;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// Live platform settings on the operator origin: read a group and its history, and publish over the revision the
/// caller read. Excluded from the served OpenAPI document like every operator route.
/// </summary>
internal static class PlatformSettingsOperatorRoutes
{
    /// <summary>The route parameter naming the settings group.</summary>
    internal const string GroupParameter = "group";

    private const string Prefix = "/internal/operator/settings";

    private const int MaxBodyBytes = 16 * 1024;

    private static readonly JsonDocumentOptions BodyOptions = new() { AllowDuplicateProperties = false, MaxDepth = 4 };

    /// <summary>Maps the settings routes on the operator ingress.</summary>
    internal static void MapPlatformSettingsOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var reads = app.MapGroup(Prefix)
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();
        reads.MapGet($"/{{{GroupParameter}}}", ViewAsync);
        reads.MapGet($"/{{{GroupParameter}}}/history", HistoryAsync);

        var publish = app.MapGroup(Prefix)
            .ExcludeFromDescription()
            .RequireOperatorSettingsPublish()
            .AddEndpointFilter<ResultEndpointFilter>();
        publish.MapPut($"/{{{GroupParameter}}}", PublishAsync)
            .WithMetadata(new RequestBodyLimitMetadata(MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
    }

    private static Task<Result<SettingsView>> ViewAsync(
        string group, HttpContext context, PlatformSettingsAdministration settings) =>
        settings.ViewAsync(context, group, context.RequestAborted);

    private static async Task<Result<SettingsHistoryPage>> HistoryAsync(
        string group, HttpContext context, PlatformSettingsAdministration settings) =>
        EdgeInputs.LimitError(context.Request.Query["limit"], out var limit) is { } error
            ? Result.Failure<SettingsHistoryPage>(error)
            : await settings
                .HistoryAsync(context, group, EdgeInputs.Cursor(context), limit, context.RequestAborted)
                .ConfigureAwait(false);

    private static async Task<Result<SettingsView>> PublishAsync(
        string group, HttpContext context, PlatformSettingsAdministration settings)
    {
        if (ExpectedRevision(context, out var expected) is { } precondition)
        {
            return Result.Failure<SettingsView>(precondition);
        }

        // Read here rather than bound, so nothing of an unauthenticated caller's body is ever parsed.
        SettingsPublishRequest? request = null;
        if (context.Request.HasJsonContentType())
        {
            try
            {
                using var body = await JsonDocument
                    .ParseAsync(context.Request.Body, BodyOptions, context.RequestAborted)
                    .ConfigureAwait(false);
                if (!UnstorableJsonText.HasUnpairedSurrogate(body.RootElement))
                {
                    request = SettingsPublishRequest.Parse(body.RootElement.Clone());
                }
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                // Answered below; the parser's message can quote the body, so it is not passed on. The second type is
                // a member name it cannot transcode while looking for duplicates.
            }
        }

        return request is null
            ? Result.Failure<SettingsView>(Error.BadRequest(
                "the request body must be a JSON object with \"fields\" and optionally \"secrets\"",
                [new ErrorDetail("body", "invalid_json")]))
            : await settings
                .PublishAsync(context, group, expected, request, context.RequestAborted)
                .ConfigureAwait(false);
    }

    // Exactly one strong entity tag naming a revision: a wildcard would publish over whatever is there.
    private static Error? ExpectedRevision(HttpContext context, out Guid expected)
    {
        expected = Guid.Empty;
        var header = context.Request.Headers[HeaderNames.IfMatch];
        if (header.Count == 0)
        {
            return new Error(
                "precondition_required",
                "send If-Match with the ETag of the revision you read",
                StatusCodes.Status428PreconditionRequired,
                Details: [new ErrorDetail(HeaderNames.IfMatch, "required")]);
        }

        var tag = header.Count == 1 ? header[0]!.Trim() : string.Empty;
        return tag is ['"', .. var id, '"'] && Guid.TryParseExact(id, "D", out expected)
            ? null
            : Error.BadRequest(
                "If-Match must be the ETag of one revision", [new ErrorDetail(HeaderNames.IfMatch, "invalid")]);
    }
}
