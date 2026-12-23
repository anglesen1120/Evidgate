using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Google;
using Evidgate.Modules.Identity.Login.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// The workforce sign-in: an authorization-code flow with PKCE against the platform owner's Google
/// Workspace client, run by the same provider and ID token validation as customer login, with its own
/// client, state cookie and admission rule. A verified token is not enough: the tenant, the attestation and
/// the server-side operator list must all admit it.
/// </summary>
internal sealed class OperatorSignIn
{
    /// <summary>The state cookie of a pending staff sign-in.</summary>
    internal const string StateCookieName = "__Host-evidgate_operator_login";

    /// <summary>Data Protection purpose of the state cookie, separate from customer login.</summary>
    internal const string StateCookiePurpose = "Evidgate.Operator.StateCookie.v1";

    /// <summary>The named client of the workforce code exchange.</summary>
    internal const string HttpClientName = "Evidgate.Operator.Google.Token";

    /// <summary>Lifetime of one pending sign-in.</summary>
    internal static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);

    /// <summary>The detail path of the refusal that closes sign-in until the attestation is current.</summary>
    internal const string AssurancePointer = "/operator/assurance";

    /// <summary>Where the callback leaves the pending return path, so a refusal can offer the same page again.</summary>
    internal static readonly object PendingReturnKey = new();

    private const string Provider = "operator";

    private const int MaxCodeLength = 2048;

    private readonly OperatorAuthOptions _options;
    private readonly IOptions<GoogleLoginOptions> _workforce;
    private readonly LoginStateCookie _cookie;
    private readonly GoogleIdTokenValidator _validator;
    private readonly IHttpClientFactory _clients;
    private readonly ILogger<GoogleLoginProvider> _providerLogger;
    private readonly ILoginReplayCache _replay;
    private readonly ExchangeRateLimiter _limiter;
    private readonly OperatorSessions _sessions;
    private readonly OperatorSessionStore _store;
    private readonly TimeProvider _clock;
    private readonly OperatorConsole _console;

    public OperatorSignIn(
        IOptions<OperatorAuthOptions> options,
        IOptions<GoogleLoginOptions> customer,
        IDataProtectionProvider protection,
        IGoogleJwksProvider jwks,
        IHttpClientFactory clients,
        ILogger<GoogleLoginProvider> providerLogger,
        ILoginReplayCache replay,
        ExchangeRateLimiter limiter,
        OperatorSessions sessions,
        OperatorSessionStore store,
        TimeProvider clock,
        OperatorConsole console)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(customer);

        _options = options.Value;
        _workforce = WorkforceEndpoints(customer.Value);
        _cookie = new LoginStateCookie(protection, clock, StateCookieName, StateCookiePurpose, () => StateLifetime);
        _validator = new GoogleIdTokenValidator(jwks, _workforce, clock);
        _clients = clients;
        _providerLogger = providerLogger;
        _replay = replay;
        _limiter = limiter;
        _sessions = sessions;
        _store = store;
        _clock = clock;
        _console = console;
    }

    /// <summary>Writes the pending-sign-in cookie and redirects to the provider.</summary>
    internal async Task<Result> StartAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.Headers.CacheControl = "no-store";

        if (await ThrottleAsync(context, "operator-start:", cost: 1, cancellationToken).ConfigureAwait(false) is { } throttled)
        {
            return Result.Failure(throttled);
        }

        if (Unusable() is { } unusable)
        {
            return unusable;
        }

        var state = LoginAttemptSecrets.New();
        var nonce = LoginAttemptSecrets.New();
        var verifier = LoginAttemptSecrets.New();
        var authorization = CreateProvider().BuildAuthorizationUrl(new LoginAuthorizationRequest(
            state, nonce, LoginAttemptSecrets.Challenge(verifier), _options.CallbackUri!, _options.ClientId!));

        _cookie.Write(context, new LoginStatePayload(
            LoginStateCookie.PayloadVersion,
            Provider,
            state,
            nonce,
            verifier,
            OperatorPaths.ResolveReturn(context.Request.Query["returnUrl"], _console.IsPresent),
            _clock.GetUtcNow(),
            LoginStatePayload.PurposeLogin,
            LinkUserId: null));

        EvidgateTelemetry.RecordLoginAttempt(Provider, "started");

        return Result.Success<IResult>(Results.Redirect(authorization.AbsoluteUri), StatusCodes.Status302Found);
    }

    /// <summary>Completes one pending sign-in: one use of the state, the code exchange, then admission.</summary>
    internal async Task<Result> CompleteAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.Headers.CacheControl = "no-store";

        // Read and delete the pending sign-in before anything can refuse: one attempt, one use.
        var presented = context.Request.Cookies[StateCookieName];
        _cookie.Delete(context);

        // The cookie just went, so a refusal below can only send the operator back where they were from here.
        var pending = _cookie.Unprotect(presented);
        context.Items[PendingReturnKey] = pending?.ReturnUrl;

        if (await ThrottleAsync(context, "operator-callback:", cost: 2, cancellationToken).ConfigureAwait(false) is { } throttled)
        {
            return Result.Failure(throttled);
        }

        if (Unusable() is { } unusable)
        {
            return unusable;
        }

        var query = context.Request.Query;
        var code = query["code"].ToString();
        if (pending is null
            || pending.Provider != Provider
            || !LoginAttemptSecrets.FixedTimeEquals(pending.State, query["state"].ToString())
            || query.ContainsKey("error")
            || code.Length is 0 or > MaxCodeLength)
        {
            return Refuse(LoginErrors.TokenInvalid, ApiErrorCode.TokenInvalid);
        }

        try
        {
            if (!await _replay.TryConsumeAsync(Provider + ":" + pending.State, StateLifetime, cancellationToken).ConfigureAwait(false))
            {
                return Refuse(LoginErrors.TokenInvalid, "replayed");
            }

            var exchanged = await CreateProvider()
                .CompleteAsync(
                    new LoginCallbackRequest(
                        code,
                        pending.Verifier,
                        pending.Nonce,
                        _options.CallbackUri!,
                        new LoginClient(_options.ClientId!, _options.ClientSecret!, SecretVersion: null)),
                    cancellationToken)
                .ConfigureAwait(false);

            if (exchanged.Identity is not { } identity)
            {
                return exchanged.Failure == LoginFailure.ProviderUnavailable
                    ? Refuse(LoginErrors.ProviderUnavailable, ApiErrorCode.Unavailable)
                    : Refuse(LoginErrors.TokenInvalid, ApiErrorCode.TokenInvalid);
            }

            return await AdmitAsync(context, identity, pending.ReturnUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            return Refuse(LoginErrors.ProviderUnavailable, ApiErrorCode.Unavailable);
        }
        catch (TimeoutException)
        {
            return Refuse(LoginErrors.ProviderUnavailable, ApiErrorCode.Unavailable);
        }
    }

    private async Task<Result> AdmitAsync(
        HttpContext context, VerifiedIdentity identity, string returnUrl, CancellationToken cancellationToken)
    {
        // The claim of the validated token, never the request: an account outside the tenant has another or none.
        if (!string.Equals(identity.HostedDomain, _options.HostedDomain, StringComparison.OrdinalIgnoreCase))
        {
            await _store
                .RecordRefusalAsync(GoogleEndpoints.Issuer, identity.Subject, "tenant_mismatch", cancellationToken)
                .ConfigureAwait(false);

            return Refuse(NotAdmitted, "tenant_mismatch");
        }

        var opened = await _sessions
            .OpenAsync(context, GoogleEndpoints.Issuer, identity.Subject, cancellationToken)
            .ConfigureAwait(false);

        if (opened.Session is null)
        {
            return Refuse(NotAdmitted, opened.Outcome == OperatorSignInOutcome.Disabled ? "disabled_operator" : "unknown_operator");
        }

        EvidgateTelemetry.RecordLoginAttempt(Provider, "completed");

        return Result.Success<IResult>(Results.Redirect(returnUrl), StatusCodes.Status302Found);
    }

    /// <summary>The refusal that holds before any provider call: not configured, or the attestation lapsed.</summary>
    private Result? Unusable()
    {
        if (!_sessions.IsAvailable)
        {
            return Refuse(
                new Error(ApiErrorCode.Unavailable, "operator sign-in is not configured", StatusCodes.Status503ServiceUnavailable),
                "not_configured");
        }

        var assurance = OperatorAssuranceRule.Evaluate(
            _options.Assurance, DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime));

        if (assurance == OperatorAssurance.Current)
        {
            return null;
        }

        var reason = assurance switch
        {
            OperatorAssurance.Missing => "assurance_missing",
            OperatorAssurance.Expired => "assurance_expired",
            _ => "assurance_future",
        };

        return Refuse(
            new Error(
                ApiErrorCode.Forbidden,
                "operator sign-in is closed until the two-step verification attestation is current",
                StatusCodes.Status403Forbidden,
                Details: [new ErrorDetail(AssurancePointer, reason)]),
            reason);
    }

    private static readonly Error NotAdmitted = Error.Forbidden("this account may not sign in to the operator console");

    private static Result Refuse(Error error, string outcome)
    {
        EvidgateTelemetry.RecordLoginAttempt(Provider, outcome);

        return Result.Failure(error);
    }

    private ValueTask<Error?> ThrottleAsync(HttpContext context, string prefix, int cost, CancellationToken cancellationToken) =>
        RateLimitGate.AcquireAsync(
            context,
            _limiter,
            RateSurface.Login,
            prefix + ClientIp.LimiterKey(context),
            cost,
            "too many sign-in attempts; retry later",
            cancellationToken);

    private GoogleLoginProvider CreateProvider() =>
        new(_clients.CreateClient(HttpClientName), _validator, _workforce, _providerLogger);

    /// <summary>The customer login's Google endpoints and budgets; the workforce client travels with each request.</summary>
    private static IOptions<GoogleLoginOptions> WorkforceEndpoints(GoogleLoginOptions customer) =>
        Microsoft.Extensions.Options.Options.Create(new GoogleLoginOptions
        {
            AuthorizationEndpoint = customer.AuthorizationEndpoint,
            TokenEndpoint = customer.TokenEndpoint,
            JwksUri = customer.JwksUri,
            ClockSkewSeconds = customer.ClockSkewSeconds,
            HttpTimeoutSeconds = customer.HttpTimeoutSeconds,
            MaxResponseBytes = customer.MaxResponseBytes,
        });
}
