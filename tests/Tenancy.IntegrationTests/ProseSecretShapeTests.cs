using Evidgate.BuildingBlocks.SharedKernel.Security;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The shared secret rule for typed prose: a credential is found however the writer wraps, labels or punctuates it, and
/// ordinary Vietnamese and English test guidance, commit ids, digests and local links are not mistaken for one.
/// </summary>
public sealed class ProseSecretShapeTests
{
    // Token-shaped and worthless, assembled so the repository secret scan does not read them as keys.
    private const string Tail = "0123456789abcdefghij" + "ABCDEFGHIJ456789";
    private const string Token = "gh" + "p_" + Tail;
    private const string Jwt = "ey" + "JhbGciOiJIUzI1NiJ9.eyJzdWIiOiJxYS11c2VyIn0.c2lnbmF0dXJlLXZhbHVl";
    private const string Hex32 = "0123456789abcdef" + "0123456789abcdef";
    private const string Hex40 = Hex32 + "01234567";
    private const string Hex64 = Hex32 + Hex32;
    private const string Opaque = "Zx9qP2mVt7" + "Lk4Ns8Wd1";

    [Theory]
    [InlineData("**" + Token + "**")]
    [InlineData("see**" + Token + "**now")]
    [InlineData("[docs](" + Token + ")")]
    [InlineData("\u201C" + Token + "\u201D")]
    [InlineData("«sk_l" + "ive_abcdefghijklmnop»")]
    [InlineData("key:" + Token)]
    [InlineData("label:" + Hex32)]
    [InlineData("VAR=postgres" + "://user:pw@db.test/app")]
    [InlineData("key:https:" + "//user:pw@host.test/x")]
    [InlineData("[docs](https:" + "//user:pw@host.test)")]
    [InlineData("Authorization: Bas" + "ic dXNlcjpwdw==")]
    [InlineData("Proxy-Authorization:Bas" + "ic dXNlcjpw")]
    [InlineData("Authorization: Bas" + "ic dXNlcjpw now")]
    [InlineData("Authorization: Bea" + "rer " + Opaque)]
    [InlineData("Bea" + "rer example-test-credential")]
    [InlineData("Use \"Bea" + "rer q8Zt3RkP" + "0vLm9XwB2nYc5HsD7JfA4GeU\" here.")]
    [InlineData("**Authorization**: `Bea" + "rer " + Opaque + "`")]
    [InlineData("checked with " + Hex40 + ".")]
    [InlineData("**password**" + "=hunter2")]
    [InlineData("`password`" + "=hunter2")]
    [InlineData("MDEyMzQ1" + "Njc4OWFiY2RlZg==?")]
    [InlineData("https://x.test/a?t=" + Token)]
    [InlineData("https://x.test/" + Token)]
    [InlineData("checked with\u2026" + Token + "\u200B")]
    [InlineData("{postgre" + "s://svc:" + "not-a-real-one@db/app}")]
    [InlineData("{Bea" + "rer " + Tail + "}")]
    [InlineData("wJalrXU" + "tnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY")]
    [InlineData("AWS=wJalrXU" + "tnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY")]
    [InlineData("Đăng nhập bằng khoá:" + Token + ".")]
    [InlineData("Mật khẩu: pass" + "word=hunter2")]
    [InlineData("Bea" + "rer qwertyuiopasdfghjkl")]
    [InlineData("token:" + Hex64)]
    [InlineData("sha1 " + Hex64)]
    [InlineData("q8Zt3RkP" + "0vLm9XwB2nYc5HsD7JfA4GeU")]
    [InlineData("Log in with " + Token + " first.")]
    [InlineData("abc_" + Opaque + "-" + Opaque)]
    [InlineData("Deploy #" + Token)]
    [InlineData("xong." + Token + " nhé")]
    [InlineData("keys/sk_l" + "ive_abcdefghijklmnop")]
    [InlineData("acct@" + Opaque + Opaque)]
    [InlineData("https://x.test/cb?key=" + Hex32)]
    [InlineData("https://x.test/#" + Opaque + Opaque)]
    [InlineData("[docs](https://x.test)" + Hex32)]
    [InlineData("1.https:" + "//user:pw@host.test/x")]
    [InlineData(Hex32 + "https://example.test/login")]
    [InlineData("https://" + Hex40 + "@git.example.test/org/repo.git")]
    [InlineData("curl -H \"Authorization: Bea" + "rer staging-admin-token-2024\" https://api.test")]
    [InlineData("Authorization: Bea" + "rer mysecrettoken1234 -v")]
    [InlineData("Authorization: Bea" + "rer tok123")]
    [InlineData("Authorization: Bea" + "rer : abcdefghij1234klmn")]
    [InlineData("Bea" + "rer:\n```\nabcdefghij1234klmn\n```")]
    [InlineData("Use Bea" + "rer mysecrettoken1234 to sign in.")]
    [InlineData("Use Bea" + "rer MySuperSecretTokenValue here.")]
    [InlineData("Use Bas" + "ic dXNlcjpwdw== now.")]
    [InlineData("tok" + "en 8f3kd9s2mQx7Lp1a")]
    [InlineData("Do not commit. " + Hex40)]
    [InlineData("Webhook HMAC uses SHA256\n" + Hex64)]
    [InlineData("tok" + "en= hunter2value")]
    [InlineData("sec" + "ret= abc123")]
    [InlineData("log in with pw" + "d=abc first")]
    [InlineData("https:" + "//ci:hunter2pass@registry.test/team/app@sha256:" + Hex64)]
    [InlineData("pass" + "word=hunter2@commit=" + Hex40)]
    [InlineData(Token + "@sha256:" + Hex64)]
    [InlineData("https://app.test/connect?dsn=postgre" + "s:" + "//admin:hunter2@db.internal/app")]
    [InlineData("https://a.test;https:" + "//user:pw@b.test")]
    [InlineData("xong." + Jwt + " nhé")]
    [InlineData("keys/" + Jwt)]
    [InlineData("Authorization: Bea" + "rer $uperSecretPassword")]
    [InlineData("Staging uses Bea" + "rer. abcdefghij1234klmn")]
    public void ProseLooksSecret_CredentialInAWritingShape_IsTrue(string text) =>
        SecretShape.ProseLooksSecret(text).ShouldBeTrue(text);

    [Theory]
    [InlineData("Include basic positive/negative cases.")]
    [InlineData("Cover basic positive/negative scenarios and boundaries")]
    [InlineData("basic. Internationalisation")]
    [InlineData("Bas" + "ic internationalisation")]
    [InlineData("Check bearer authentication-oriented scenarios.")]
    [InlineData("Bao gồm các trường hợp basic tích cực/tiêu cực.")]
    [InlineData("Kiểm tra xác thực Basic. Quốc-tế-hoá sau đó.")]
    [InlineData("checkout/payment-flow/step-2/validation")]
    [InlineData("release-2024-q3-regression-smoke-suite")]
    [InlineData("Chạy bộ kiểm-thử/thanh-toán/bước-2/xác-nhận-đơn")]
    [InlineData("Fixed in commit " + Hex40 + ".")]
    [InlineData("Đã sửa ở commit " + Hex40 + ".")]
    [InlineData("sha256:" + Hex64)]
    [InlineData("Hash sha256:" + Hex64 + " unchanged, see http://localhost:4200/projects/018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f/requirements.")]
    [InlineData("Mở http://localhost:4200/projects/018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f/requirements để xem.")]
    [InlineData("Build branch feature/login-a1b2c3d4-retry-flow")]
    [InlineData("Authorization: Bea" + "rer <token>")]
    [InlineData("Authorization: Bas" + "ic {{credentials}}")]
    [InlineData("The Authorization: header uses Bas" + "ic authentication.")]
    [InlineData("Verify the CSRF token is rejected after logout.")]
    [InlineData("Bas" + "ic QA")]
    [InlineData("token is expired")]
    [InlineData("The bearer token was rotated yesterday.")]
    [InlineData("Plain guidance with a colon: and a full stop.")]
    [InlineData("Priority: high; cover (boundary) and [negative] paths.")]
    [InlineData("Gửi Authorization: Bea" + "rer token hết hạn và mong đợi 401.")]
    [InlineData("src/Modules/Evidgate.Modules.Authoring/Domain/RoleProfileDocument.cs")]
    [InlineData("SHA-256: " + Hex64)]
    [InlineData("commit id " + Hex40)]
    [InlineData("commit=" + Hex40)]
    [InlineData("image node:22@sha256:" + Hex64)]
    [InlineData("Authorization: Bea" + "rer {{accessToken}}")]
    [InlineData("Authorization: Bea" + "rer <accessToken>")]
    [InlineData("Authorization: Bea" + "rer $TOKEN")]
    [InlineData("/projects/018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f/requirements")]
    [InlineData("See https://github.com/org/repo/commit/" + Hex40 + " and user@example.com about #regression-2024.")]
    [InlineData("Run the Bas" + "ic regression-suite-2024 today, token expires in 3600 seconds.")]
    [InlineData("Authorization: Bea" + "rer {{ accessToken }}")]
    [InlineData("{\"Authorization\":\"Bea" + "rer {{accessToken}}\"}")]
    [InlineData("(Authorization: Bea" + "rer {{accessToken}})")]
    [InlineData("**Authorization: Bea" + "rer {{accessToken}}**")]
    [InlineData("Logs never contain `tok" + "en=`. Reject them.")]
    [InlineData("Reject the expired token. ISO27001 requires an audit entry.")]
    [InlineData("Logs never contain tok" + "en=\n- Expect 400")]
    public void ProseLooksSecret_OrdinaryProse_IsFalse(string text) =>
        SecretShape.ProseLooksSecret(text).ShouldBeFalse(text);

    [Fact]
    public void ProseLooksSecret_ManyUrlsInOneWord_AllocatesLinearly()
    {
        var text = string.Concat(Enumerable.Repeat("abcdefgh://", 18_000));
        var before = GC.GetAllocatedBytesForCurrentThread();

        SecretShape.ProseLooksSecret(text).ShouldBeFalse();

        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBeLessThan(20_000_000);
    }
}
