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

/// <summary>
/// The Entra ID-token claim matrix and provider flow against <see cref="FakeEntraIdp"/>: the identity is
/// <c>{tid}:{oid}</c>, the issuer is bound to the token's own tenant (both the <c>iss</c> claim and the signing
/// key's per-key <c>issuer</c>), an address is taken only when <c>xms_edov</c> is the JSON boolean <c>true</c>,
/// and every failure of the token, the key set or the token endpoint lands on the typed failure.
/// </summary>
/// <remarks>Pure: no database, no network, no host. The keys and tokens are minted at runtime by the fake IdP.</remarks>
// The assembly fixture of this project (DatabaseFixture) needs Docker, so the smoke build, which has none, skips Category=Docker.
[Trait("Category", "Docker")]
public sealed class EntraTokenValidationTests
{
    private static readonly Guid PersonalTenant = new("9188040d-6c67-4c5b-b112-36a304b66dad");

    [Fact]
    public async Task EntraValidToken_YieldsTheVerifiedIdentity()
    {
        var idp = new FakeEntraIdp();

        var result = await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken);

        result.Failure.ShouldBeNull();
        var identity = result.Identity.ShouldNotBeNull();
        identity.Provider.ShouldBe("entra");
        identity.Subject.ShouldBe(FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId));
        identity.EntraTenantId.ShouldBe(FakeEntraIdp.TenantId);
        identity.Email.ShouldBe(FakeEntraIdp.Email);
        identity.EmailVerified.ShouldBeTrue();
        identity.DisplayName.ShouldBe(FakeEntraIdp.DisplayName);
        identity.HostedDomain.ShouldBeNull();
    }

    [Fact]
    public async Task EntraSubject_IsNeverBuiltFromSubOrNames()
    {
        var idp = new FakeEntraIdp();

        var result = await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken);

        var identity = result.Identity.ShouldNotBeNull();
        identity.Subject.ShouldBe($"{FakeEntraIdp.TenantId:D}:{FakeEntraIdp.ObjectId:D}");
        identity.Subject.ShouldNotContain("pairwise");
        identity.Subject.ShouldNotContain("upn");
        identity.Subject.ShouldNotContain("preferred");
        identity.Subject.ShouldNotContain("unique");
    }

    [Fact]
    public async Task EntraSubject_IsLowercaseDGuids()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag =>
        {
            bag["tid"] = FakeEntraIdp.TenantId.ToString("D").ToUpperInvariant();
            bag["oid"] = FakeEntraIdp.ObjectId.ToString("D").ToUpperInvariant();
        });

        var result = await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken);

        result.Identity.ShouldNotBeNull().Subject.ShouldBe(FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData(1)]
    public async Task EntraEmailWithoutBooleanEdov_IsNotAVerifiedAddress(object? edov)
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag =>
        {
            if (edov is null)
            {
                bag.Remove("xms_edov");
            }
            else
            {
                bag["xms_edov"] = edov;
            }
        });

        var result = await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken);

        var identity = result.Identity.ShouldNotBeNull("an unverified address is not a reason to refuse the sign-in");
        identity.Email.ShouldBeNull();
        identity.EmailVerified.ShouldBeFalse();
        identity.EntraTenantId.ShouldBe(FakeEntraIdp.TenantId);
    }

    [Fact]
    public async Task EntraBooleanEdovWithoutEmail_IsNoAddress()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag.Remove("email"));

        var result = await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken);

        var identity = result.Identity.ShouldNotBeNull();
        identity.Email.ShouldBeNull();
        identity.EmailVerified.ShouldBeFalse();
    }

    [Fact]
    public async Task EntraWrongAudience_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.Audience = "another-client-id");

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraIssuerOfAnotherTenant_IsTokenInvalid()
    {
        // The tid names our tenant, but iss names another: the issuer is bound to the token's own tid.
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.Issuer = EntraEndpoints.IssuerOf(FakeEntraIdp.OtherTenantId));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraKeyIssuerOfAnotherTenant_IsTokenInvalid()
    {
        // The claim is right, but the signing key's published issuer names a fixed other tenant.
        var idp = new FakeEntraIdp();
        idp.Key.Issuer = $"https://login.microsoftonline.com/{FakeEntraIdp.OtherTenantId:D}/v2.0";

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraKeyWithoutIssuer_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        idp.Key.Issuer = null;

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraFixedTenantKeyIssuer_IsAcceptedOnlyForThatTenant()
    {
        var idp = new FakeEntraIdp();
        idp.Key.Issuer = EntraEndpoints.IssuerOf(FakeEntraIdp.TenantId);

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Identity
            .ShouldNotBeNull();

        var other = idp.Mint(spec => spec.TenantId = FakeEntraIdp.OtherTenantId);
        (await idp.Validator.ValidateAsync(other, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid, "a fixed-tenant key issuer is never substituted for another tenant");
    }

    [Fact]
    public async Task EntraTemplatedKeyIssuer_IsAcceptedForAnotherOrganizationTenant()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.TenantId = FakeEntraIdp.OtherTenantId);

        var identity = (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken))
            .Identity.ShouldNotBeNull();
        identity.EntraTenantId.ShouldBe(FakeEntraIdp.OtherTenantId);
    }

    [Theory]
    [InlineData("tid")]
    [InlineData("oid")]
    public async Task EntraMissingTenantOrObject_IsTokenInvalid(string claim)
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag.Remove(claim));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Theory]
    [InlineData("tid")]
    [InlineData("oid")]
    public async Task EntraAllZeroGuid_IsTokenInvalid(string claim)
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag[claim] = Guid.Empty.ToString("D"));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Theory]
    [InlineData("tid")]
    [InlineData("oid")]
    public async Task EntraNonGuid_IsTokenInvalid(string claim)
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag[claim] = "not-a-guid");

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraPersonalAccountsTenant_IsRefused()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.TenantId = PersonalTenant);

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraExpiredToken_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.ExpiresOffset = TimeSpan.FromMinutes(-5));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraExpiredWithinSkew_IsAccepted()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.ExpiresOffset = TimeSpan.FromSeconds(-30));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Identity
            .ShouldNotBeNull();
    }

    [Fact]
    public async Task EntraNotBeforeBeyondSkew_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.NotBeforeOffset = TimeSpan.FromSeconds(61));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraNonceMismatch_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag["nonce"] = "another-nonce");

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraNonceMissing_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag.Remove("nonce"));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraAlgorithmNone_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.Unsigned = true);

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraAlgorithmHs256WithThePublicKey_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var publicKeyBytes = idp.Key.Rsa.ExportRSAPublicKey();
        var token = idp.Mint(spec => spec.SigningCredentials =
            new SigningCredentials(new SymmetricSecurityKey(publicKeyBytes), SecurityAlgorithms.HmacSha256));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraKidMissingOrUnknown_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var missing = idp.Mint(spec => spec.OmitKeyId = true);
        (await idp.Validator.ValidateAsync(missing, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);

        var stranger = new FakeEntraKey("unknown-kid");
        var unknown = idp.Mint(spec =>
        {
            spec.SigningKey = stranger;
            spec.SigningCredentials = stranger.Credentials();
        });
        (await idp.Validator.ValidateAsync(unknown, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraBadSignature_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var impostor = new FakeEntraKey(idp.Key.KeyId);
        var token = idp.Mint(spec => spec.SigningCredentials = impostor.Credentials());

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraJwksUnavailable_IsProviderUnavailable()
    {
        var idp = new FakeEntraIdp();
        idp.JwksHandler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.ProviderUnavailable);
    }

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
