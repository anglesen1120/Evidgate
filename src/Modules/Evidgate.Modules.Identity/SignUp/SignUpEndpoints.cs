using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Endpoints;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Modules.Identity.Sessions.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Identity.SignUp;

/// <summary>
/// <c>POST /v1/auth/sign-up</c>: checks what the person accepted and whether new accounts are admitted, then sends
/// the browser to Google with that acceptance inside the protected state cookie. Nothing is written here.
/// </summary>
internal static class SignUpEndpoints
{
    internal const int MaxBodyBytes = 4096;

    private const string GoogleProvider = "google";

    private const string LimiterPrefix = "sign-up:";

    private const string NoStore = "no-store";

    private static readonly JsonSerializerOptions BodyOptions =
        new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static RouteGroupBuilder Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        // Exempt like invite staging: there is no session to bind a token to, and a cross-site form post cannot be
        // labelled application/json.
        group.MapPost("/sign-up", StartAsync)
            .WithJsonBodyLimit()
            .WithMetadata(XsrfExemptMetadata.Instance)
            .Produces<SignUpStartResponse>(StatusCodes.Status200OK)
            .WithSummary("Start a self-service sign-up: check the accepted documents and answer Google's authorization URL");

        return group;
    }

    private static async Task<Result> StartAsync(
        HttpContext context,
        IEnumerable<ILoginProvider> providers,
        LoginClients clients,
        LoginStateCookie cookie,
        IReleasedDocuments released,
        NpgsqlDataSource dataSource,
        ExchangeRateLimiter limiter,
        IOptions<LoginOptions> options,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = NoStore;

        // Before the body is read: an anonymous caller spends only its own window of the sign-in budget.
        if (await LoginEndpoints
                .ThrottleAsync(context, limiter, LimiterPrefix + ClientIp.LimiterKey(context), cost: 1, cancellationToken)
                .ConfigureAwait(false) is { } throttled)
        {
            return Result.Failure(throttled);
        }

        var login = options.Value;
        if (OriginCheck.Refused(context, login) is { } foreign)
        {
            return Result.Failure(foreign);
        }

        var (request, bodyError) = await ReadAsync(context, cancellationToken).ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure(bodyError);
        }

        var acceptance = new SignUpAcceptance(request!.Terms, request.Privacy);
        if (await RefusalAsync(context, acceptance, released, dataSource, login, cancellationToken).ConfigureAwait(false)
            is { } refused)
        {
            return refused;
        }

        var (selected, client) = await LoginProviderCatalog
            .FindAsync(providers, clients, GoogleProvider, cancellationToken)
            .ConfigureAwait(false);
        if (selected is null)
        {
            return LoginErrors.Unavailable(context, GoogleProvider, login);
        }

        var returnUrl = ReturnUrlPolicy.Resolve(request.ReturnUrl);
        var began = LoginEndpoints.BeginAuthorization(
            context, selected, client, cookie, options, clock, returnUrl, linkUserId: null, acceptance);

        if (!began.IsSuccess)
        {
            return Result.Failure(began.Error!);
        }

        EvidgateTelemetry.RecordLoginAttempt(selected.Name, "started");

        return Result.Success(new SignUpStartResponse(began.Value.AbsoluteUri));
    }

    /// <summary>Both released documents accepted as they are now, and new accounts admitted now; else why not.</summary>
    private static async Task<Result?> RefusalAsync(
        HttpContext context,
        SignUpAcceptance acceptance,
        IReleasedDocuments released,
        NpgsqlDataSource dataSource,
        LoginOptions login,
        CancellationToken cancellationToken)
    {
        if (acceptance.Check(released) is { } refused)
        {
            return Result.Failure(SignUpErrors.Count(refused));
        }

        try
        {
            return await IsOpenAsync(dataSource, cancellationToken).ConfigureAwait(false)
                ? null
                : Result.Failure(SignUpErrors.Count(SignUpErrors.Closed));
        }
        catch (NpgsqlException)
        {
            return LoginErrors.Unavailable(context, GoogleProvider, login);
        }
    }

    private static async Task<(SignUpStartRequest? Request, Error? Error)> ReadAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var (body, error) = await BoundedJsonBody.ReadAsync(context, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return (null, error);
        }

        using (body)
        {
            try
            {
                return body!.RootElement.ValueKind == JsonValueKind.Object
                    ? (body.RootElement.Deserialize<SignUpStartRequest>(BodyOptions), null)
                    : (null, BoundedJsonBody.Invalid("the request body must be a JSON object"));
            }
            catch (JsonException)
            {
                return (null, BoundedJsonBody.Invalid("a member of the request body has the wrong type"));
            }
        }
    }

    // No switch row reads as shut: only an explicit true opens the door.
    private static async Task<bool> IsOpenAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("select evidgate_resolve.sign_up_open()");

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }
}

/// <summary>The body of <c>POST /v1/auth/sign-up</c>.</summary>
internal sealed record SignUpStartRequest(AcceptedDocument? Terms, AcceptedDocument? Privacy, string? ReturnUrl);

/// <summary>Where the browser goes next to prove who it is.</summary>
internal sealed record SignUpStartResponse(string AuthorizationUrl);
