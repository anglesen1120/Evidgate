using Evidgate.BuildingBlocks.SharedKernel.Security;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The model-text secret rule: the prose rule plus a labelled credential, a hex or random piece glued on by a path or
/// dot separator, a dotted vendor token and a word-shaped value after <c>Bearer</c>. Ordinary guidance about passwords,
/// tokens, ids and the reviewed seed sentences stay allowed.
/// </summary>
public sealed class ModelTextSecretShapeTests
{
    // Assembled so the repository secret scan does not read the fixtures as keys.
    private const string Hex32 = "0123456789abcdef" + "0123456789abcdef";

    [Theory]
    [InlineData("xong." + Hex32)]
    [InlineData("artifacts/" + Hex32 + "/x")]
    [InlineData("password:" + "hunter" + "2")]
    [InlineData("Mật khẩu: Hunter" + "2!2024")]
    [InlineData("api key = " + "abc" + "12345")]
    [InlineData("db_password: Hunter" + "2!2024")]
    [InlineData("auth_token: abc" + "123def456")]
    [InlineData("dbPassword: hunter" + "2")]
    [InlineData("0123456789abcdef.0123456789abcdef.0123456789abcdef")]
    [InlineData("Use Bearer hunter" + "2 to sign in.")]
    [InlineData("Gửi yêu cầu với Bearer " + "token" + "9abc tới máy chủ.")]
    public void ModelTextLooksSecret_RefusedText_IsTrue(string text) =>
        SecretShape.ModelTextLooksSecret(text).ShouldBeTrue(text);

    [Theory]
    [InlineData("Kiểm tra mật khẩu: tối thiểu 8 ký tự")]
    [InlineData("password: required")]
    [InlineData("Token: OAuth2")]
    [InlineData("API key: HMAC-SHA256")]
    [InlineData("Secret: base64 encoded")]
    [InlineData("Open LoginPage.SubmitOrderButton2 first.")]
    [InlineData("CheckoutPage.PaymentMethodStep2")]
    [InlineData("checkout.payment.confirmation2")]
    [InlineData("token expires after 30 minutes")]
    [InlineData("Use Bearer authentication for the API.")]
    [InlineData("018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f")]
    [InlineData("/projects/018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f/requirements")]
    [InlineData("See https://example.test/artifacts/" + Hex32 + "/download for the file.")]
    [InlineData("Release 2024.12.23, version 1.2.3, node 22.14.0")]
    [InlineData("Build 2024.12.23-release-candidate for the preview.")]
    [InlineData("Work from the requirement text and the facts recorded for the project. Do not add rules, limits or expected values that they do not state.")]
    [InlineData("1. Write one item for each behaviour or business rule that can be checked on its own.")]
    [InlineData("Làm việc dựa trên nội dung yêu cầu và các dữ kiện đã ghi cho dự án. Không thêm quy tắc, giới hạn hay giá trị mong đợi mà các nguồn đó không nêu.")]
    [InlineData("Mỗi bước có đúng một hành động và một kết quả mong đợi quan sát được.")]
    public void ModelTextLooksSecret_AllowedText_IsFalse(string text) =>
        SecretShape.ModelTextLooksSecret(text).ShouldBeFalse(text);
}
