using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Google;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>AC1: the two-step verification attestation must be present, at most 90 days old and current at the callback.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpAssuranceTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewSubject() => "operator-" + Guid.CreateVersion7().ToString("N");

    private static DateOnly Today => DateOnly.FromDateTime(GoogleTestHarness.Now.UtcDateTime);

    private static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(90, true)]
    [InlineData(91, false)]
    public async Task Attestation_is_accepted_at_ninety_days_and_refused_at_ninety_one(int ageDays, bool accepted)
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture, assuranceCheckedOn: DateText(Today.AddDays(-ageDays)));
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync("/internal/operator/auth/start", Token);

        if (accepted)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Found);
        }
        else
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await ErrorCodeAsync(response)).ShouldBe("forbidden");
            (await AssuranceReasonAsync(response)).ShouldBe("assurance_expired");
        }

        (await host.SessionCountAsync(subject)).ShouldBe(0L);
    }

    [Theory]
    [InlineData("missing", null, "assurance_missing")]
    [InlineData("old", "2026-01-01", "assurance_expired")]
    [InlineData("future", "2026-10-26", "assurance_future")]
    public async Task Attestation_must_be_present_current_and_not_in_the_future(
        string kind, string? checkedOn, string expectedReason)
    {
        var subject = NewSubject();
        using var host = kind == "missing"
            ? new OperatorHttpTestHost(fixture, includeAssurance: false)
            : new OperatorHttpTestHost(fixture, assuranceCheckedOn: checkedOn);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync("/internal/operator/auth/start", Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(response)).ShouldBe("forbidden");
        (await AssuranceReasonAsync(response)).ShouldBe(expectedReason);
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
    }

    [Fact]
    public async Task Attestation_expiring_between_start_and_callback_refuses_the_callback()
    {
        var subject = NewSubject();
        var clockStart = new DateTimeOffset(Today.ToDateTime(new TimeOnly(23, 57)), TimeSpan.Zero);
        using var host = new OperatorHttpTestHost(
            fixture, assuranceCheckedOn: DateText(Today.AddDays(-90)), clockStart: clockStart);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        var pending = await host.StartAsync(client);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        using var response = await host.CallbackAsync(client, pending, actorSubject: subject);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(response)).ShouldBe("forbidden");
        (await AssuranceReasonAsync(response)).ShouldBe("assurance_expired");
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
    }

    [Fact]
    public async Task Callback_of_a_host_without_the_attestation_refuses_with_assurance_missing()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture, includeAssurance: false);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync(
            "/internal/operator/auth/callback?state=state&code=authorization-code", Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(response)).ShouldBe("forbidden");
        (await AssuranceReasonAsync(response)).ShouldBe("assurance_missing");
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }

    private static async Task<string> AssuranceReasonAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("details")
            .EnumerateArray()
            .Where(detail => detail.GetProperty("path").GetString() == "/operator/assurance")
            .Select(detail => detail.GetProperty("reason").GetString()!)
            .Single();
    }
}
