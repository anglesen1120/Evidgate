using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Entra;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Login.Entra;

/// <summary>The provider half: the code exchange, composition, the outbound allow list and log redaction.</summary>
public sealed partial class EntraTokenValidationTests
{
    [Fact]
    public async Task EntraProvider_HappyPath_ExchangesTheCodeAndReturnsTheIdentity()
    {
        var idp = new FakeEntraIdp();

        var result = await idp.Provider.CompleteAsync(idp.Callback(), TestContext.Current.CancellationToken);

        result.Failure.ShouldBeNull();
        var identity = result.Identity.ShouldNotBeNull();
        identity.Provider.ShouldBe("entra");
        identity.Subject.ShouldBe(FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId));
        identity.EntraTenantId.ShouldBe(FakeEntraIdp.TenantId);
        identity.Email.ShouldBe(FakeEntraIdp.Email);

        idp.TokenHandler.Calls.ShouldBe(1);
        idp.JwksHandler.Calls.ShouldBe(1);
        var form = Decode(idp.TokenHandler.Bodies.Single());
        form["grant_type"].ShouldBe("authorization_code");
        form["code"].ShouldBe("test-authorization-code");
        form["client_id"].ShouldBe(FakeEntraIdp.ClientId);
        form["client_secret"].ShouldBe(FakeEntraIdp.ClientSecret);
        form["code_verifier"].ShouldBe("test-code-verifier-0123456789abcdef");
    }

    [Fact]
    public void EntraProvider_AuthorizationUrl_CarriesTheOidcAndPkceParameters()
    {
        var idp = new FakeEntraIdp();
        var request = new LoginAuthorizationRequest("test-state-1", FakeEntraIdp.DefaultNonce, "test-code-challenge-1", FakeEntraIdp.RedirectUri);

        var url = idp.Provider.BuildAuthorizationUrl(request);

        url.AbsoluteUri.ShouldStartWith("https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize?");
        var query = Decode(url.Query.TrimStart('?'));
        query["response_type"].ShouldBe("code");
        query["client_id"].ShouldBe(FakeEntraIdp.ClientId);
        query["redirect_uri"].ShouldBe(FakeEntraIdp.RedirectUri.AbsoluteUri);
        query["scope"].ShouldBe("openid profile email");
        query["state"].ShouldBe("test-state-1");
        query["nonce"].ShouldBe(FakeEntraIdp.DefaultNonce);
        query["code_challenge"].ShouldBe("test-code-challenge-1");
        query["code_challenge_method"].ShouldBe("S256");
    }

    [Fact]
    public async Task EntraProvider_RejectedCode_IsTokenInvalid_AndIsNeverRetried()
    {
        var idp = new FakeEntraIdp();
        idp.TokenHandler.Respond = (_, _) => Task.FromResult(FakeEntraHandler.Json(
            """{"error":"invalid_grant","error_description":"provider-detail"}""", HttpStatusCode.BadRequest));

        var result = await idp.Provider.CompleteAsync(idp.Callback(), TestContext.Current.CancellationToken);

        result.Failure.ShouldBe(LoginFailure.TokenInvalid);
        idp.TokenHandler.Calls.ShouldBe(1, "an authorization code is single-use, so the POST is never retried");
        idp.JwksHandler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task EntraProvider_RedirectResponse_IsNotFollowed()
    {
        var idp = new FakeEntraIdp();
        idp.TokenHandler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://token.evidgate-attacker.test/token", UriKind.Absolute) },
        });

        var result = await idp.Provider.CompleteAsync(idp.Callback(), TestContext.Current.CancellationToken);

        result.Failure.ShouldBe(LoginFailure.ProviderUnavailable);
        idp.TokenHandler.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task EntraProvider_IdTokenWithAnotherNonce_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        idp.IdTokenOverride = () => idp.Mint(claims: bag => bag["nonce"] = "another-nonce");

        var result = await idp.Provider.CompleteAsync(idp.Callback(), TestContext.Current.CancellationToken);

        result.Failure.ShouldBe(LoginFailure.TokenInvalid);
        idp.JwksHandler.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task EntraProvider_Unconfigured_IsProviderUnavailable_WithoutAnOutboundCall()
    {
        var idp = new FakeEntraIdp(options: FakeEntraIdp.Options(clientSecret: null));

        idp.Provider.IsConfigured.ShouldBeFalse();
        var result = await idp.Provider.CompleteAsync(idp.Callback(), TestContext.Current.CancellationToken);

        result.Failure.ShouldBe(LoginFailure.ProviderUnavailable);
        idp.TokenHandler.Calls.ShouldBe(0);
        idp.JwksHandler.Calls.ShouldBe(0);
    }

    [Fact]
    public void EntraComposition_Unconfigured_IsNotOffered()
    {
        var idp = new FakeEntraIdp();
        using var services = idp.Compose(
            settings: new Dictionary<string, string?> { ["ClientId"] = string.Empty },
            secret: null);

        var providers = services.GetServices<ILoginProvider>().ToArray();
        var provider = providers.ShouldHaveSingleItem();
        provider.Name.ShouldBe("entra");
        provider.IsOffered.ShouldBeFalse("without both settings Entra is off and answers like an unknown provider");
        LoginProviderCatalog.Find(providers, "entra").ShouldBeNull();
    }

    [Fact]
    public void EntraComposition_Configured_IsOffered()
    {
        var idp = new FakeEntraIdp();
        using var services = idp.Compose();

        var providers = services.GetServices<ILoginProvider>().ToArray();
        var provider = providers.ShouldHaveSingleItem();
        provider.IsOffered.ShouldBeTrue();
        LoginProviderCatalog.Find(providers, "entra").ShouldBeSameAs(provider);
    }

    [Fact]
    public void EntraComposition_HalfConfigured_FailsAtStartUp_NamingTheMissingSetting()
    {
        var idp = new FakeEntraIdp();

        var missingSecret = Should.Throw<OptionsValidationException>(() =>
        {
            using var services = idp.Compose(secret: null);
            _ = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<EntraLoginOptions>>().Value;
        });
        missingSecret.Message.ShouldContain("EVIDGATE__OIDC__ENTRA__CLIENTSECRET");

        var missingId = Should.Throw<OptionsValidationException>(() =>
        {
            using var services = idp.Compose(settings: new Dictionary<string, string?> { ["ClientId"] = string.Empty });
            _ = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<EntraLoginOptions>>().Value;
        });
        missingId.Message.ShouldContain("EVIDGATE:OIDC:ENTRA:ClientId");
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/common/oauth2/v2.0/token")]
    [InlineData("https://login.microsoftonline.com/organizations/oauth2/v2.0/token")]
    [InlineData("https://login.microsoft.com/organizations/oauth2/v2.0/token")]
    public async Task EntraOutboundAllowlist_AllowsOnlyTheMicrosoftAuthorityHosts(string uri)
    {
        var (invoker, inner) = AllowlistHandler();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(uri, UriKind.Absolute));
        using var response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        inner.Calls.ShouldBe(1);
    }

    [Theory]
    [InlineData("https://token.evidgate-attacker.test/token")]
    [InlineData("http://login.microsoftonline.com/organizations/oauth2/v2.0/token")]
    [InlineData("https://login.microsoftonline.com:8443/organizations/oauth2/v2.0/token")]
    public async Task EntraOutboundAllowlist_RefusesAnotherHostHttpOrPort(string uri)
    {
        var (invoker, inner) = AllowlistHandler();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(uri, UriKind.Absolute));

        await Should.ThrowAsync<InvalidOperationException>(() => invoker.SendAsync(request, TestContext.Current.CancellationToken));
        inner.Calls.ShouldBe(0);
    }

    [Fact]
    public void EntraOutboundClients_DoNotFollowRedirects_AndKeepTheAllowlist()
    {
        var idp = new FakeEntraIdp();
        using var provider = idp.Compose(replaceHandlers: false);
        var handlers = provider.GetRequiredService<IHttpMessageHandlerFactory>();

        foreach (var client in new[] { EntraLoginHttpClients.TokenClient, EntraLoginHttpClients.JwksClient })
        {
            using var root = handlers.CreateHandler(client);
            var chain = Handlers(root).ToArray();

            chain.OfType<EntraOutboundAllowlistHandler>().Count()
                .ShouldBe(1, $"{client} must refuse a request outside the allowlist");
            var primary = chain.OfType<SocketsHttpHandler>().ToArray();
            primary.Length.ShouldBe(1, $"{client} must own the primary handler");
            primary[0].AllowAutoRedirect.ShouldBeFalse($"{client} must never follow a redirect to another host");
        }
    }

    [Fact]
    public async Task EntraProvider_NoTokenTenantObjectAddressOrSecretEverReachesALogLine()
    {
        using var logs = new Evidgate.Testing.CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        var idp = new FakeEntraIdp(loggers: loggers);
        var token = idp.Mint();
        idp.IdTokenOverride = () => token;
        idp.TokenHandler.Respond = (_, _) => Task.FromResult(FakeEntraHandler.Json(
            """{"error":"invalid_grant","error_description":"provider-said-this"}""", HttpStatusCode.BadRequest));

        await idp.Provider.CompleteAsync(idp.Callback(), TestContext.Current.CancellationToken);
        idp.TokenHandler.Respond = (_, _) => Task.FromResult(FakeEntraHandler.Json(FakeEntraIdp.TokenResponse(token)));
        idp.IdTokenOverride = null;
        idp.Key.Issuer = $"https://login.microsoftonline.com/{FakeEntraIdp.OtherTenantId:D}/v2.0";
        await idp.Provider.CompleteAsync(idp.Callback(), TestContext.Current.CancellationToken);

        var entries = logs.Entries;
        entries.ShouldNotBeEmpty();
        foreach (var text in entries.SelectMany(entry => entry.Texts))
        {
            text.ShouldNotContain(token);
            text.ShouldNotContain(FakeEntraIdp.ClientSecret);
            text.ShouldNotContain(FakeEntraIdp.TenantId.ToString("D"), Case.Insensitive);
            text.ShouldNotContain(FakeEntraIdp.ObjectId.ToString("D"), Case.Insensitive);
            text.ShouldNotContain(FakeEntraIdp.Email, Case.Insensitive);
        }

        foreach (var entry in entries)
        {
            entry.Exception.ShouldBeNull("attached exceptions can leak provider details");
            entry.Message.ShouldStartWith("Entra login completion failed: ");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(129)]
    public async Task EntraProvider_MissingOrOversizedVerifier_IsTokenInvalid_WithoutAnOutboundCall(int verifierLength)
    {
        var idp = new FakeEntraIdp();
        var callback = idp.Callback() with { CodeVerifier = new string('v', verifierLength) };

        var result = await idp.Provider.CompleteAsync(callback, TestContext.Current.CancellationToken);

        result.Failure.ShouldBe(LoginFailure.TokenInvalid);
        idp.TokenHandler.Calls.ShouldBe(0, "a missing or over-long PKCE verifier is refused before the token endpoint");
        idp.JwksHandler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task EntraUnknownKid_RefreshesOnceInsideTheWindowThenFailsClosed()
    {
        var idp = new FakeEntraIdp();
        var stranger = new FakeEntraKey("unknown-kid");
        var unknown = idp.Mint(spec =>
        {
            spec.SigningKey = stranger;
            spec.SigningCredentials = stranger.Credentials();
        });

        (await idp.Validator.ValidateAsync(unknown, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
        idp.JwksHandler.Calls.ShouldBe(1, "an unknown kid forces exactly one refresh");

        var rotated = new FakeEntraKey("rotated-kid");
        idp.Keys.Add(rotated);
        var rotatedToken = idp.Mint(spec =>
        {
            spec.SigningKey = rotated;
            spec.SigningCredentials = rotated.Credentials();
        });
        (await idp.Validator.ValidateAsync(rotatedToken, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid, "inside the minimum refresh window the cache fails closed without another fetch");
        idp.JwksHandler.Calls.ShouldBe(1);

        idp.Clock.Advance(TimeSpan.FromSeconds(31));
        (await idp.Validator.ValidateAsync(rotatedToken, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Identity
            .ShouldNotBeNull("after the window the refresh finds the rotated key");
        idp.JwksHandler.Calls.ShouldBe(2);
    }

    [Fact]
    public async Task EntraConcurrentUnknownKids_ShareOneFetch()
    {
        var idp = new FakeEntraIdp();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        idp.JwksHandler.Respond = async (_, cancellationToken) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return FakeEntraHandler.Json(idp.JwksJson());
        };
        var stranger = new FakeEntraKey("unknown-kid");
        var token = idp.Mint(spec =>
        {
            spec.SigningKey = stranger;
            spec.SigningCredentials = stranger.Credentials();
        });

        var cancellationToken = TestContext.Current.CancellationToken;
        var first = idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, cancellationToken);
        await entered.Task.WaitAsync(cancellationToken);
        var second = idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, cancellationToken);
        release.SetResult();

        (await first).Failure.ShouldBe(LoginFailure.TokenInvalid);
        (await second).Failure.ShouldBe(LoginFailure.TokenInvalid);
        idp.JwksHandler.Calls.ShouldBe(1, "concurrent unknown kids share the one refresh");
    }

    [Fact]
    public async Task EntraJwksRefreshMetric_CarriesOnlyTheClosedTags()
    {
        var measurements = new ConcurrentQueue<(string[] Keys, string? Provider, string? Outcome)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, publisher) =>
            {
                if (instrument.Meter.Name == OidcLoginMetrics.MeterName
                    && instrument.Name == OidcLoginMetrics.JwksRefreshCounterName)
                {
                    publisher.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
        {
            if (instrument.Name != OidcLoginMetrics.JwksRefreshCounterName)
            {
                return;
            }

            var pairs = tags.ToArray();
            measurements.Enqueue((
                pairs.Select(pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray(),
                pairs.FirstOrDefault(pair => pair.Key == OidcLoginMetrics.ProviderTag).Value as string,
                pairs.FirstOrDefault(pair => pair.Key == OidcLoginMetrics.OutcomeTag).Value as string));
        });
        listener.Start();

        var idp = new FakeEntraIdp();
        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken))
            .Identity.ShouldNotBeNull();

        // The counter is process-wide, so Google tests running beside this one land here too.
        measurements.ShouldContain(
            measurement => measurement.Provider == OidcLoginMetrics.Entra && measurement.Outcome == OidcLoginMetrics.Succeeded,
            "one Entra JWKS fetch is one measurement of evidgate_oidc_jwks_refresh_total");
        foreach (var measurement in measurements)
        {
            measurement.Keys.ShouldBe([OidcLoginMetrics.OutcomeTag, OidcLoginMetrics.ProviderTag], ignoreOrder: true);
        }
    }

    private static (HttpMessageInvoker Invoker, FakeEntraHandler Inner) AllowlistHandler()
    {
        var inner = new FakeEntraHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var allowlist = new EntraOutboundAllowlistHandler { InnerHandler = inner };

        return (new HttpMessageInvoker(allowlist), inner);
    }

    private static IEnumerable<HttpMessageHandler> Handlers(HttpMessageHandler root)
    {
        for (var current = root; current is not null; current = current is DelegatingHandler { InnerHandler: { } next } ? next : null)
        {
            yield return current;
        }
    }

    private static Dictionary<string, string> Decode(string encoded)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in encoded.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            separator.ShouldBeGreaterThan(-1);
            result[Uri.UnescapeDataString(pair[..separator])] = Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' '));
        }

        return result;
    }
}
