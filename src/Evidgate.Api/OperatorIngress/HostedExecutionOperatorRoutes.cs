using System.Globalization;
using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The operator's stop switch for everything hosted: read it, stop it, open it again. It belongs to the platform, so
/// any signed-in operator with a recent sign-in may set it; the database checks that and records each change.
/// Excluded from the served OpenAPI document.
/// </summary>
internal static class HostedExecutionOperatorRoutes
{
    private const string Switch = "/hosted-execution/switch";

    private const string Open = "open";

    private const string Stopped = "stopped";

    /// <summary>Maps the hosted execution switch routes on the operator ingress.</summary>
    internal static void MapHostedExecutionOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var reads = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();
        reads.MapGet(Switch, ReadAsync);

        var writes = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorStaffCommand()
            .AddEndpointFilter<ResultEndpointFilter>();
        writes.MapPost(Switch, SetAsync)
            .WithMetadata(new RequestBodyLimitMetadata(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false));
    }

    private static async Task<Result<HostedExecutionSwitchResponse>> ReadAsync(
        HttpContext context,
        OperatorSessions sessions,
        OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<HostedExecutionSwitchResponse>(SupportGrantRequests.Unauthenticated);
        }

        var read = await HostedExecutionSwitchAdministration
            .ReadAsync(store.DataSource, hashes, context.RequestAborted)
            .ConfigureAwait(false);
        return Answer(context, read);
    }

    private static async Task<Result<HostedExecutionSwitchResponse>> SetAsync(
        HttpContext context,
        HostedExecutionSwitchAdministration switches,
        OperatorSessions sessions,
        OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<HostedExecutionSwitchResponse>(SupportGrantRequests.Unauthenticated);
        }

        if (OperatorRequests.ExpectedTag(context, out var tag) is { } precondition)
        {
            return Result.Failure<HostedExecutionSwitchResponse>(precondition);
        }

        if (!int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var expected))
        {
            return Result.Failure<HostedExecutionSwitchResponse>(OperatorRequests.InvalidTag);
        }

        if (await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } body
            || TermsOf(body) is not { } terms)
        {
            return Result.Failure<HostedExecutionSwitchResponse>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"state\" (open or stopped) and \"reason\""));
        }

        var written = await switches
            .SetAsync(
                store.DataSource, hashes, terms.Open, terms.Reason, expected, SupportRequestIds.RequestId,
                context.RequestAborted)
            .ConfigureAwait(false);
        return Answer(context, written);
    }

    private static Result<HostedExecutionSwitchResponse> Answer(
        HttpContext context, Result<HostedExecutionSwitch> result)
    {
        if (!result.IsSuccess)
        {
            return Result.Failure<HostedExecutionSwitchResponse>(result.Error!);
        }

        var current = result.Value;
        context.Response.Headers[HeaderNames.ETag] =
            string.Create(CultureInfo.InvariantCulture, $"\"{current.Version}\"");
        return Result.Success(new HostedExecutionSwitchResponse(
            current.Open ? Open : Stopped, current.Reason, current.SetBy, current.At, current.Version));
    }

    private static (bool Open, string Reason)? TermsOf(JsonElement body)
    {
        if (body.GetPropertyCount() != 2
            || !body.TryGetProperty("state", out var state)
            || state.ValueKind != JsonValueKind.String
            || state.GetString() is not (Open or Stopped)
            || !body.TryGetProperty("reason", out var reason)
            || OperatorRequests.ReasonOf(reason) is not { } why)
        {
            return null;
        }

        return (state.ValueEquals(Open), why);
    }
}

/// <summary>The hosted execution switch: <c>open</c> or <c>stopped</c>, why, by whom, and its version.</summary>
internal sealed record HostedExecutionSwitchResponse(
    string State, string? Reason, Guid? SetBy, DateTimeOffset? At, int Version);
