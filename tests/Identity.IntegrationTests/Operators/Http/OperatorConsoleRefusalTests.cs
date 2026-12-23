using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Operators;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Refusal → reason allow-list, navigation detection and the address a refused navigation lands on.</summary>
public sealed class OperatorConsoleRefusalTests : IDisposable
{
    private readonly OperatorConsoleTestDirectory _directory = OperatorConsoleTestDirectory.Create();
    private readonly OperatorConsole _console;

    public OperatorConsoleRefusalTests() =>
        _console = new OperatorConsole(
            Options.Create(new OperatorAuthOptions { ConsoleDirectory = _directory.Root }),
            new TestEnvironment(_directory.Root),
            NullLogger<OperatorConsole>.Instance);

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData(429, null, "throttled")]
    [InlineData(503, null, "unavailable")]
    [InlineData(500, null, "unavailable")]
    [InlineData(403, "/operator/assurance", "closed")]
    [InlineData(403, null, "refused")]
    [InlineData(401, null, "attempt")]
    [InlineData(400, null, "attempt")]
    public void Every_refusal_maps_to_its_allow_listed_reason(int status, string? detailPath, string expected)
    {
        var error = new Error("code", "message", status, Details: detailPath is null ? null : [new ErrorDetail(detailPath, "why")]);

        OperatorConsoleRefusal.ReasonOf(error).ShouldBe(expected);
    }

    [Fact]
    public void A_successful_attempt_or_an_absent_console_has_no_redirect()
    {
        var navigation = Navigation("text/html");

        OperatorConsoleRefusal.Location(_console, navigation, Result.Success()).ShouldBeNull();

        var absent = new OperatorConsole(
            Options.Create(new OperatorAuthOptions { ConsoleDirectory = Path.Combine(_directory.Root, "missing") }),
            new TestEnvironment(_directory.Root),
            NullLogger<OperatorConsole>.Instance);
        OperatorConsoleRefusal.Location(absent, navigation, Refused(401)).ShouldBeNull();
    }

    [Fact]
    public void A_throttled_navigation_carries_the_retry_after_as_wait()
    {
        var context = Navigation("text/html");
        context.Response.Headers.RetryAfter = "42";

        var location = OperatorConsoleRefusal.Location(_console, context, Refused(429));

        location.ShouldBe("/internal/operator/console/vi/sign-in?reason=throttled&wait=42");
        context.Response.Headers.ContainsKey("Retry-After").ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("soon")]
    [InlineData("999999999")]
    public void An_unusable_or_absent_retry_after_leaves_wait_out(string? retryAfter)
    {
        var context = Navigation("text/html");
        if (retryAfter is not null)
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        OperatorConsoleRefusal.Location(_console, context, Refused(429))
            .ShouldBe("/internal/operator/console/vi/sign-in?reason=throttled");
    }

    [Theory]
    [InlineData(null, "vi")]
    [InlineData("vi-VN,vi;q=0.9", "vi")]
    [InlineData("en-US,en;q=0.9", "en")]
    [InlineData("fr-FR,fr;q=0.9,en;q=0.5", "en")]
    [InlineData("fr-FR", "vi")]
    public void The_browser_language_picks_a_console_locale(string? acceptLanguage, string expected)
    {
        var context = Navigation("text/html");
        if (acceptLanguage is not null)
        {
            context.Request.Headers.AcceptLanguage = acceptLanguage;
        }

        OperatorConsoleRefusal.Location(_console, context, Refused(401))!
            .ShouldBe($"/internal/operator/console/{expected}/sign-in?reason=attempt");
    }

    [Theory]
    [InlineData("/internal/operator/console/vi/settings", true)]
    [InlineData("/internal/operator/console/", true)]
    [InlineData("//evil.test/internal/operator/console/", false)]
    [InlineData("/internal/operator/session", false)]
    [InlineData("https://evil.test/", false)]
    public void Only_a_console_return_path_travels_in_the_redirect(string returnUrl, bool kept)
    {
        var context = Navigation("text/html");
        context.Request.QueryString = new QueryString("?returnUrl=" + Uri.EscapeDataString(returnUrl));

        var location = OperatorConsoleRefusal.Location(_console, context, Refused(401))!;

        if (kept)
        {
            location.ShouldBe(
                "/internal/operator/console/vi/sign-in?reason=attempt&returnUrl=" + Uri.EscapeDataString(returnUrl));
        }
        else
        {
            location.ShouldBe("/internal/operator/console/vi/sign-in?reason=attempt");
        }
    }

    [Theory]
    [InlineData("/internal/operator/console/en/settings", "vi-VN", "en")]
    [InlineData("/internal/operator/console/vi/settings", "en-US", "vi")]
    public void The_locale_of_the_asked_page_wins_over_the_browser_language(
        string returnUrl, string acceptLanguage, string expected)
    {
        var context = Navigation("text/html");
        context.Request.Headers.AcceptLanguage = acceptLanguage;
        context.Items[OperatorSignIn.PendingReturnKey] = returnUrl;

        OperatorConsoleRefusal.Location(_console, context, Refused(403))!.ShouldBe(
            $"/internal/operator/console/{expected}/sign-in?reason=refused&returnUrl={Uri.EscapeDataString(returnUrl)}");
    }

    [Theory]
    [InlineData("navigate", null, true)]
    [InlineData("Navigate", "application/json", true)]
    [InlineData("cors", "text/html", false)]
    [InlineData("same-origin", "text/html", false)]
    [InlineData(null, "text/html,application/xhtml+xml", true)]
    [InlineData(null, "application/json", false)]
    [InlineData(null, "*/*", false)]
    [InlineData(null, null, false)]
    public void A_navigation_is_a_navigate_fetch_mode_or_an_html_accept_without_the_header(
        string? mode, string? accept, bool expected)
    {
        var context = Navigation(accept);
        if (mode is not null)
        {
            context.Request.Headers["Sec-Fetch-Mode"] = mode;
        }

        OperatorConsoleRefusal.IsNavigation(context.Request).ShouldBe(expected);
    }

    private static Result Refused(int status) => Result.Failure(new Error("code", "message", status));

    private static DefaultHttpContext Navigation(string? accept)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        if (accept is not null)
        {
            context.Request.Headers.Accept = accept;
        }

        return context;
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";

        public string ApplicationName { get; set; } = "Evidgate.Api";

        public string ContentRootPath { get; set; } = root;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
