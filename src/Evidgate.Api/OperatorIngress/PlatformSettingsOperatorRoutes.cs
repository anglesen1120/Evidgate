using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Endpoints;
using Evidgate.Modules.Identity.Operators.Settings;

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
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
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

        var request = await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is { } body
            ? SettingsPublishRequest.Parse(body)
            : null;

        return request is null
            ? Result.Failure<SettingsView>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"fields\" and optionally \"secrets\""))
            : await settings
                .PublishAsync(context, group, expected, request, context.RequestAborted)
                .ConfigureAwait(false);
    }

    /// <summary>The revision the caller read, from its <c>If-Match</c>.</summary>
    internal static Error? ExpectedRevision(HttpContext context, out Guid expected)
    {
        expected = Guid.Empty;
        return OperatorRequests.ExpectedTag(context, out var tag) is { } error
            ? error
            : Guid.TryParseExact(tag, "D", out expected) ? null : OperatorRequests.InvalidTag;
    }
}
