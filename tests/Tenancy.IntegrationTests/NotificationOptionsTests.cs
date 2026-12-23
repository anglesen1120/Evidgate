using Evidgate.Modules.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Boot validation for the mail channel: mails are off outside Development until the sender and public base URL
/// are valid, and a failure message names the key without ever echoing the configured value.
/// </summary>
public sealed class NotificationOptionsTests
{
    private const string ValidFrom = "Evidgate <no-reply@evidgate.test>";
    private const string ValidBaseUrl = "https://app.evidgate.test";
    private const string ValidPepper = NotificationTestWorld.TestPepper;

    [Fact]
    public void Production_EnabledAndMissingFrom_FailsWithoutEchoingValues()
    {
        var result = Validate(Environments.Production, enabled: true, from: null, baseUrl: ValidBaseUrl);

        result.Succeeded.ShouldBeFalse();
        result.FailureMessage!.ShouldContain("EVIDGATE__NOTIFICATIONS__FROM");
    }

    [Fact]
    public void Production_FromWithControlCharacters_FailsWithoutLeakingTheAttempt()
    {
        const string bad = "Evidgate\r\nBcc: attacker@example.invalid <no-reply@evidgate.test>";

        var result = Validate(Environments.Production, enabled: true, from: bad, baseUrl: ValidBaseUrl);

        result.Succeeded.ShouldBeFalse();
        result.FailureMessage!.ShouldContain("EVIDGATE__NOTIFICATIONS__FROM");
        result.FailureMessage!.ShouldNotContain("attacker@example.invalid");
        result.FailureMessage!.ShouldNotContain("Bcc");
    }

    [Fact]
    public void Production_MalformedFrom_FailsWithoutEchoingTheAttempt()
    {
        const string bad = "not-a-mailbox@";

        var result = Validate(Environments.Production, enabled: true, from: bad, baseUrl: ValidBaseUrl);

        result.Succeeded.ShouldBeFalse();
        result.FailureMessage!.ShouldNotContain(bad);
    }

    [Fact]
    public void Production_EnabledAndMissingOrNonHttpPublicBaseUrl_FailsWithoutEchoingValue()
    {
        const string bad = "ftp://internal.invalid";

        var missing = Validate(Environments.Production, enabled: true, from: ValidFrom, baseUrl: null);
        var wrongScheme = Validate(Environments.Production, enabled: true, from: ValidFrom, baseUrl: bad);

        foreach (var result in new[] { missing, wrongScheme })
        {
            result.Succeeded.ShouldBeFalse();
            result.FailureMessage!.ShouldContain("EVIDGATE:Login:PublicBaseUrl");
            result.FailureMessage!.ShouldNotContain("internal.invalid");
        }
    }

    [Fact]
    public void Production_ValidConfiguration_Succeeds_AndDisabledNeverRequiresIt()
    {
        Validate(Environments.Production, enabled: true, from: ValidFrom, baseUrl: ValidBaseUrl, pepper: ValidPepper)
            .Succeeded.ShouldBeTrue();
        Validate(Environments.Production, enabled: false, from: null, baseUrl: null)
            .Succeeded.ShouldBeTrue();
        Validate(Environments.Development, enabled: true, from: null, baseUrl: null)
            .Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void Production_EnabledAndMissingOrUnusablePepper_FailsWithoutEchoingIt()
    {
        var missing = Validate(Environments.Production, enabled: true, from: ValidFrom, baseUrl: ValidBaseUrl, pepper: null);
        var unusable = Validate(Environments.Production, enabled: true, from: ValidFrom, baseUrl: ValidBaseUrl, pepper: "too-short");

        foreach (var result in new[] { missing, unusable })
        {
            result.Succeeded.ShouldBeFalse();
            result.FailureMessage!.ShouldContain("EVIDGATE__NOTIFICATIONS__SUPPRESSIONPEPPER");
            result.FailureMessage!.ShouldNotContain("too-short");
        }
    }

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(
        string environmentName,
        bool enabled,
        string? from,
        string? baseUrl,
        string? pepper = ValidPepper)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EVIDGATE:Notifications:EmailEnabled"] = enabled ? "true" : "false",
                ["EVIDGATE:Notifications:From"] = from,
                ["EVIDGATE:Login:PublicBaseUrl"] = baseUrl,
                ["EVIDGATE:Notifications:SuppressionPepper"] = pepper,
            })
            .Build();
        var options = new NotificationOptions { EmailEnabled = enabled, From = from, SuppressionPepper = pepper };
        return new NotificationOptionsValidator(config, HealingLlmTestConfiguration.Host(environmentName))
            .Validate(null, options);
    }
}
