using System.Globalization;
using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.SignUpSwitch;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The operator's switch for self sign-up: read it, open it with two ceilings, shut it. It belongs to the platform,
/// so any signed-in operator with a recent sign-in may set it; the database checks that and records each change.
/// Excluded from the served OpenAPI document.
/// </summary>
internal static class SignUpOperatorRoutes
{
    private const string Switch = "/sign-up/switch";

    private const string Open = "open";

    private const string Closed = "closed";

    private const int MaxCeiling = 100_000;

    private const string BodyHint =
        "the request body must be a JSON object with \"state\" (open or closed), \"max_total\" and "
        + "\"max_per_day\" (whole numbers from 0 to 100000) and \"reason\"";

    /// <summary>Maps the sign-up switch routes on the operator ingress.</summary>
    internal static void MapSignUpOperatorEndpoints(this WebApplication app)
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

    private static async Task<Result<SignUpSwitchResponse>> ReadAsync(
        HttpContext context, OperatorSessions sessions, OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<SignUpSwitchResponse>(SupportGrantRequests.Unauthenticated);
        }

        var read = await SignUpSwitchAdministration
            .ReadAsync(store.DataSource, hashes, context.RequestAborted)
            .ConfigureAwait(false);
        return Answer(context, read);
    }

    private static async Task<Result<SignUpSwitchResponse>> SetAsync(
        HttpContext context,
        SignUpSwitchAdministration switches,
        OperatorSessions sessions,
        OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<SignUpSwitchResponse>(SupportGrantRequests.Unauthenticated);
        }

        if (OperatorRequests.ExpectedTag(context, out var tag) is { } precondition)
        {
            return Result.Failure<SignUpSwitchResponse>(precondition);
        }

        if (!int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out var expected))
        {
            return Result.Failure<SignUpSwitchResponse>(OperatorRequests.InvalidTag);
        }

        if (await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } body
            || TermsOf(body) is not { } terms)
        {
            return Result.Failure<SignUpSwitchResponse>(OperatorRequests.InvalidBody(BodyHint));
        }

        var written = await switches
            .SetAsync(
                store.DataSource, hashes, terms.Open, terms.MaxTotal, terms.MaxPerDay, terms.Reason, expected,
                SupportRequestIds.RequestId, context.RequestAborted)
            .ConfigureAwait(false);
        return Answer(context, written);
    }

    private static Result<SignUpSwitchResponse> Answer(HttpContext context, Result<SignUpSwitchState> result)
    {
        if (!result.IsSuccess)
        {
            return Result.Failure<SignUpSwitchResponse>(result.Error!);
        }

        var current = result.Value;
        context.Response.Headers[HeaderNames.ETag] =
            string.Create(CultureInfo.InvariantCulture, $"\"{current.Version}\"");
        return Result.Success(new SignUpSwitchResponse(
            current.Open ? Open : Closed,
            current.MaxTotal,
            current.MaxPerDay,
            current.Reason,
            current.SetBy,
            current.At,
            current.Version));
    }

    private static (bool Open, int MaxTotal, int MaxPerDay, string Reason)? TermsOf(JsonElement body)
    {
        if (body.GetPropertyCount() != 4
            || !body.TryGetProperty("state", out var state)
            || state.ValueKind != JsonValueKind.String
            || state.GetString() is not (Open or Closed)
            || CeilingOf(body, "max_total") is not { } maxTotal
            || CeilingOf(body, "max_per_day") is not { } maxPerDay
            || !body.TryGetProperty("reason", out var reason)
            || OperatorRequests.ReasonOf(reason) is not { } why)
        {
            return null;
        }

        return (state.ValueEquals(Open), maxTotal, maxPerDay, why);
    }

    private static int? CeilingOf(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
        && number is >= 0 and <= MaxCeiling
            ? number
            : null;
}

/// <summary>Sign-up: <c>open</c> or <c>closed</c>, both ceilings, why, by whom, and its version.</summary>
internal sealed record SignUpSwitchResponse(
    string State, int MaxTotal, int MaxPerDay, string? Reason, Guid? SetBy, DateTimeOffset? At, int Version);
