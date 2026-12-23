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
public sealed partial class EntraTokenValidationTests
{
    private static readonly Guid PersonalTenant = new("9188040d-6c67-4c5b-b112-36a304b66dad");

    [Fact]
    public async Task EntraValidToken_YieldsTheVerifiedIdentity()
    {
        var idp = new FakeEntraIdp();

        var result = await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken);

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

        var result = await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken);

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

        var result = await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken);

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

        var result = await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken);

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

        var result = await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken);

        var identity = result.Identity.ShouldNotBeNull();
        identity.Email.ShouldBeNull();
        identity.EmailVerified.ShouldBeFalse();
    }

    [Fact]
    public async Task EntraWrongAudience_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.Audience = "another-client-id");

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraIssuerOfAnotherTenant_IsTokenInvalid()
    {
        // The tid names our tenant, but iss names another: the issuer is bound to the token's own tid.
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.Issuer = EntraEndpoints.IssuerOf(FakeEntraIdp.OtherTenantId));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraKeyIssuerOfAnotherTenant_IsTokenInvalid()
    {
        // The claim is right, but the signing key's published issuer names a fixed other tenant.
        var idp = new FakeEntraIdp();
        idp.Key.Issuer = $"https://login.microsoftonline.com/{FakeEntraIdp.OtherTenantId:D}/v2.0";

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraKeyWithoutIssuer_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        idp.Key.Issuer = null;

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraFixedTenantKeyIssuer_IsAcceptedOnlyForThatTenant()
    {
        var idp = new FakeEntraIdp();
        idp.Key.Issuer = EntraEndpoints.IssuerOf(FakeEntraIdp.TenantId);

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Identity
            .ShouldNotBeNull();

        var other = idp.Mint(spec => spec.TenantId = FakeEntraIdp.OtherTenantId);
        (await idp.Validator.ValidateAsync(other, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid, "a fixed-tenant key issuer is never substituted for another tenant");
    }

    [Fact]
    public async Task EntraTemplatedKeyIssuer_IsAcceptedForAnotherOrganizationTenant()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.TenantId = FakeEntraIdp.OtherTenantId);

        var identity = (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken))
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

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Theory]
    [InlineData("tid")]
    [InlineData("oid")]
    public async Task EntraAllZeroGuid_IsTokenInvalid(string claim)
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag[claim] = Guid.Empty.ToString("D"));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Theory]
    [InlineData("tid")]
    [InlineData("oid")]
    public async Task EntraNonGuid_IsTokenInvalid(string claim)
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag[claim] = "not-a-guid");

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraPersonalAccountsTenant_IsRefused()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.TenantId = PersonalTenant);

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraExpiredToken_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.ExpiresOffset = TimeSpan.FromMinutes(-5));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraExpiredWithinSkew_IsAccepted()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.ExpiresOffset = TimeSpan.FromSeconds(-30));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Identity
            .ShouldNotBeNull();
    }

    [Fact]
    public async Task EntraNotBeforeBeyondSkew_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.NotBeforeOffset = TimeSpan.FromSeconds(61));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraNonceMismatch_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag["nonce"] = "another-nonce");

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraNonceMissing_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(claims: bag => bag.Remove("nonce"));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraAlgorithmNone_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var token = idp.Mint(spec => spec.Unsigned = true);

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraAlgorithmHs256WithThePublicKey_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var publicKeyBytes = idp.Key.Rsa.ExportRSAPublicKey();
        var token = idp.Mint(spec => spec.SigningCredentials =
            new SigningCredentials(new SymmetricSecurityKey(publicKeyBytes), SecurityAlgorithms.HmacSha256));

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraKidMissingOrUnknown_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var missing = idp.Mint(spec => spec.OmitKeyId = true);
        (await idp.Validator.ValidateAsync(missing, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);

        var stranger = new FakeEntraKey("unknown-kid");
        var unknown = idp.Mint(spec =>
        {
            spec.SigningKey = stranger;
            spec.SigningCredentials = stranger.Credentials();
        });
        (await idp.Validator.ValidateAsync(unknown, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraBadSignature_IsTokenInvalid()
    {
        var idp = new FakeEntraIdp();
        var impostor = new FakeEntraKey(idp.Key.KeyId);
        var token = idp.Mint(spec => spec.SigningCredentials = impostor.Credentials());

        (await idp.Validator.ValidateAsync(token, FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.TokenInvalid);
    }

    [Fact]
    public async Task EntraJwksUnavailable_IsProviderUnavailable()
    {
        var idp = new FakeEntraIdp();
        idp.JwksHandler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        (await idp.Validator.ValidateAsync(idp.Mint(), FakeEntraIdp.DefaultNonce, FakeEntraIdp.ClientId, TestContext.Current.CancellationToken)).Failure
            .ShouldBe(LoginFailure.ProviderUnavailable);
    }
}
