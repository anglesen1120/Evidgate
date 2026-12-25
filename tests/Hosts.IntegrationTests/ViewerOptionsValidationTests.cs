using System.Security.Cryptography;
using Evidgate.Modules.Evidence.Application.Viewer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>Which viewer settings start a host and which refuse it.</summary>
public sealed class ViewerOptionsValidationTests
{
    private const string App = "https://app.evidgate.example";

    [Theory]
    [InlineData("Production", "https://reports.evidgate-usercontent.example", App)]
    [InlineData("Production", "https://reports.evidgate-usercontent.example:8443", App)]
    [InlineData("Production", "https://other.co.uk", "https://app.example.co.uk")]
    [InlineData("Development", "http://127.0.0.1:5080", "http://localhost:4200")]
    public void Validate_ASeparateOrigin_Passes(string environment, string content, string app) =>
        Validate(environment, content, app).Failed.ShouldBeFalse();

    [Theory]
    [InlineData("Production", "http://reports.usercontent.example")]
    [InlineData("Production", "https://app.evidgate.example")]
    [InlineData("Production", "https://APP.Evidgate.Example.")]
    [InlineData("Production", "https://app.evidgate.example:8443")]
    [InlineData("Production", "https://reports.app.evidgate.example")]
    [InlineData("Production", "https://reports.evidgate.example")]
    [InlineData("Production", "https://evidgate.example")]
    [InlineData("Production", "https://reports.usercontent.example/view")]
    [InlineData("Production", "https://reports.usercontent.example?x=1")]
    [InlineData("Production", "https://user@reports.usercontent.example")]
    [InlineData("Production", "reports.usercontent.example")]
    [InlineData("Production", "https://reports.usercontent.example.")]
    [InlineData("Development", "ftp://reports.usercontent.example")]
    public void Validate_AnOriginThatIsNotSeparateAndHttps_IsRefused(string environment, string content)
    {
        var result = Validate(environment, content, App);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("EVIDGATE:Viewer:ContentOrigin");
    }

    [Theory]
    [InlineData("EVIDGATE:Login:PublicBaseUrl")]
    [InlineData("EVIDGATE:Operator:Origin")]
    public void Validate_SharingASiteWithAnotherAppOrigin_IsRefused(string key)
    {
        var result = Validate(
            "Production",
            "https://reports.usercontent.example",
            App,
            new Dictionary<string, string?> { [key] = "https://staff.usercontent.example/x" });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain(key);
    }

    [Theory]
    [InlineData("https://app.evidgate.example", "https://app.evidgate.example")]
    [InlineData("https://APP.Evidgate.Example:443/", "https://app.evidgate.example")]
    [InlineData("http://localhost:4200", "http://localhost:4200")]
    [InlineData("https://bücher.example:8443", "https://xn--bcher-kva.example:8443")]
    [InlineData("http://[::1]:4200", "http://[::1]:4200")]
    public void AppSource_OfAnOrigin_IsItsAsciiForm(string origin, string source)
    {
        var options = new ViewerOptions { AppOrigin = origin };

        options.AppSource.ShouldBe(source);
    }

    [Fact]
    public void Validate_AnOriginWithoutAKeyOrAnAppOrigin_IsRefusedByName()
    {
        var validator = Validator("Production", []);

        var result = validator.Validate(null, new ViewerOptions { ContentOrigin = "https://reports.usercontent.example" });

        result.FailureMessage!.ShouldContain("EVIDGATE:Viewer:Key is required");
        result.FailureMessage!.ShouldContain("EVIDGATE:Viewer:AppOrigin");
    }

    [Theory]
    [InlineData("c2hvcnQ=")]
    [InlineData("not base64 at all, not base64 at all, not base64")]
    public void Validate_AnUnusableKey_IsRefusedWithoutEchoingIt(string key)
    {
        var result = Validator("Production", []).Validate(null, new ViewerOptions { Key = key });

        result.FailureMessage!.ShouldContain("EVIDGATE:Viewer:Key");
        result.FailureMessage!.ShouldNotContain(key);
    }

    [Theory]
    [InlineData(0, 1, 300)]
    [InlineData(4, 0, 300)]
    [InlineData(4, 5, 300)]
    [InlineData(4, 2, 0)]
    [InlineData(4, 2, 3601)]
    public void Validate_ALimitOutOfRange_IsRefused(int streams, int perOrg, int timeout)
    {
        var options = new ViewerOptions { MaxStreams = streams, MaxStreamsPerOrg = perOrg, StreamTimeoutSeconds = timeout };

        Validator("Production", []).Validate(null, options).Failed.ShouldBeTrue();
    }

    [Fact]
    public void Validate_NoContentOrigin_PassesWithNothingElseSet() =>
        Validator("Production", []).Validate(null, new ViewerOptions()).Failed.ShouldBeFalse();

    private static ValidateOptionsResult Validate(
        string environment, string content, string app, Dictionary<string, string?>? configuration = null) =>
        Validator(environment, configuration ?? []).Validate(null, new ViewerOptions
        {
            ContentOrigin = content,
            AppOrigin = app,
            Key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        });

    private static ViewerOptionsValidator Validator(string environment, Dictionary<string, string?> configuration) =>
        new(
            new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(),
            new HostingEnvironment { EnvironmentName = environment });
}
