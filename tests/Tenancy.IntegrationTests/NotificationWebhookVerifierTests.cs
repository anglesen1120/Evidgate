using System.Globalization;
using System.Text;
using Evidgate.Modules.Notifications;
using Evidgate.Modules.Notifications.Endpoints;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The Svix signature verifier on its own: the documented Svix test vector, rotation by a list of signatures, and
/// one refusal for a bad signature, a stale or future timestamp and a changed body.
/// </summary>
public sealed class NotificationWebhookVerifierTests
{
    private const string Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
    private const string VectorId = "msg_p5jXN8AQM9LWM0D4loKWxJek";
    private const string VectorTimestamp = "1614265330";
    private const string VectorSignature = "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=";
    private const string VectorBody = "{\"test\": 2432232314}";

    private static readonly DateTimeOffset VectorNow = DateTimeOffset.FromUnixTimeSeconds(1614265330);

    private static byte[] Key => NotificationSecretFormats.WebhookKey(Secret)!;

    [Fact]
    public void Svix_DocumentedTestVector_IsAccepted()
    {
        NotificationSecretFormats.WebhookKey(Secret).ShouldNotBeNull();
        SvixSignature.IsValid(
            Key, VectorId, VectorTimestamp, VectorSignature, Encoding.UTF8.GetBytes(VectorBody), VectorNow)
            .ShouldBeTrue();
    }

    [Fact]
    public void Svix_OneMatchingEntryInARotatedList_IsAccepted()
    {
        var header = "v1,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA= " + VectorSignature;

        SvixSignature.IsValid(
            Key, VectorId, VectorTimestamp, header, Encoding.UTF8.GetBytes(VectorBody), VectorNow)
            .ShouldBeTrue();
    }

    [Fact]
    public void Svix_ChangedBody_IsRefused()
    {
        SvixSignature.IsValid(
            Key, VectorId, VectorTimestamp, VectorSignature, Encoding.UTF8.GetBytes("{\"test\": 2432232315}"), VectorNow)
            .ShouldBeFalse();
    }

    [Fact]
    public void Svix_WrongSignature_IsRefused()
    {
        SvixSignature.IsValid(
            Key,
            VectorId,
            VectorTimestamp,
            "v1,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
            Encoding.UTF8.GetBytes(VectorBody),
            VectorNow)
            .ShouldBeFalse();
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void Svix_TimestampOutsideFiveMinutes_IsRefused(int offsetSeconds)
    {
        var now = VectorNow.AddSeconds(offsetSeconds);

        SvixSignature.IsValid(
            Key, VectorId, VectorTimestamp, VectorSignature, Encoding.UTF8.GetBytes(VectorBody), now)
            .ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    [InlineData(-300)]
    public void Svix_TimestampWithinFiveMinutes_IsAccepted(int offsetSeconds)
    {
        var now = VectorNow.AddSeconds(offsetSeconds);

        SvixSignature.IsValid(
            Key, VectorId, VectorTimestamp, VectorSignature, Encoding.UTF8.GetBytes(VectorBody), now)
            .ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, "1614265330", "v1,AAAA")]
    [InlineData("msg_1", null, "v1,AAAA")]
    [InlineData("msg_1", "1614265330", null)]
    [InlineData("msg_1", "not-a-number", "v1,AAAA")]
    [InlineData("msg_1", "1614265330", "v2,AAAA")]
    public void Svix_MissingOrMalformedHeader_IsRefused(string? id, string? timestamp, string? signature)
    {
        SvixSignature.IsValid(Key, id, timestamp, signature, [], VectorNow).ShouldBeFalse();
    }

    [Fact]
    public void WebhookKey_WithoutPrefix_IsNull()
    {
        NotificationSecretFormats.WebhookKey("MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw").ShouldBeNull();
    }

    [Fact]
    public void Svix_LongId_IsRefusedBeforeSigning()
    {
        var id = new string('a', SvixSignature.MaxIdLength + 1);
        var timestamp = VectorNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        SvixSignature.IsValid(Key, id, timestamp, VectorSignature, Encoding.UTF8.GetBytes(VectorBody), VectorNow)
            .ShouldBeFalse();
    }
}
