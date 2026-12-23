using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// A refused browser sign-in lands on the console's sign-in page with an allow-listed reason; every other
/// caller keeps the JSON answer it had before.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorSignInRefusalRedirectTests(DatabaseFixture fixture)
{
    private const string ConsoleSignIn = "/internal/operator/console/vi/sign-in";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_throttled_start_redirects_a_navigation_with_wait_and_keeps_json_for_other_callers()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory, extra: Limits(), callerAddress: OwnAddress());
        using var client = host.CreateOperatorClient();

        using var first = await client.GetAsync(OperatorPaths.SignInStart, Token);
        first.StatusCode.ShouldBe(HttpStatusCode.Found);

        using var navigating = await NavigateAsync(client, OperatorPaths.SignInStart);
        navigating.StatusCode.ShouldBe(HttpStatusCode.Found);
        var location = LocationOf(navigating);
        location.ShouldStartWith(ConsoleSignIn + "?reason=throttled&wait=");
        int.Parse(location.Split("&wait=")[1], System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
        navigating.Headers.Contains("Retry-After").ShouldBeFalse();

        using var api = await GetAsync(client, OperatorPaths.SignInStart, accept: "application/json");
        api.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        api.Headers.RetryAfter.ShouldNotBeNull();
        (await ErrorCodeAsync(api)).ShouldBe("rate_limited");

        using var cors = await GetAsync(
            client, OperatorPaths.SignInStart, accept: "text/html", mode: "cors");
        cors.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ErrorCodeAsync(cors)).ShouldBe("rate_limited");
    }

    [Fact]
    public async Task A_throttled_callback_redirects_a_navigation_and_keeps_json_for_other_callers()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory, extra: Limits(), callerAddress: OwnAddress());
        using var client = host.CreateOperatorClient();

        // The callback costs two units; the first attempt spends the budget and is refused for its own reasons.
        using var spending = await client.GetAsync(OperatorPaths.Callback + "?state=x&code=y", Token);
        spending.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var navigating = await NavigateAsync(client, OperatorPaths.Callback + "?state=x&code=y");
        navigating.StatusCode.ShouldBe(HttpStatusCode.Found);
        var location = LocationOf(navigating);
        location.ShouldStartWith(ConsoleSignIn + "?reason=throttled&wait=");
        navigating.Headers.Contains("Retry-After").ShouldBeFalse();

        using var api = await GetAsync(client, OperatorPaths.Callback + "?state=x&code=y", accept: "application/json");
        api.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ErrorCodeAsync(api)).ShouldBe("rate_limited");

        var pending = await host.StartAsync(client, returnUrl: "/internal/operator/console/en/settings");
        using var returning = await host.CallbackAsync(client, pending, configure: request =>
        {
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        });
        LocationOf(returning).ShouldEndWith("&returnUrl=%2Finternal%2Foperator%2Fconsole%2Fen%2Fsettings");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("expired")]
    public async Task Start_refused_for_the_attestation_redirects_a_navigation_to_closed(string state)
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = state == "missing"
            ? Host(directory, includeAssurance: false)
            : Host(directory, assuranceCheckedOn: "2025-01-01");
        using var client = host.CreateOperatorClient();

        using var navigating = await NavigateAsync(client, OperatorPaths.SignInStart);
        navigating.StatusCode.ShouldBe(HttpStatusCode.Found);
        LocationOf(navigating).ShouldBe(ConsoleSignIn + "?reason=closed");

        using var api = await GetAsync(client, OperatorPaths.SignInStart, accept: "application/json");
        api.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var body = await JsonDocument.ParseAsync(await api.Content.ReadAsStreamAsync(Token), cancellationToken: Token);
        body.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("forbidden");
        body.RootElement.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString()
            .ShouldBe(state == "missing" ? "assurance_missing" : "assurance_expired");
    }

    [Fact]
    public async Task Start_refused_for_missing_configuration_redirects_a_navigation_to_unavailable()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory, operatorConnectionString: string.Empty);
        using var client = host.CreateOperatorClient();

        using var navigating = await NavigateAsync(client, OperatorPaths.SignInStart);
        navigating.StatusCode.ShouldBe(HttpStatusCode.Found);
        LocationOf(navigating).ShouldBe(ConsoleSignIn + "?reason=unavailable");

        using var api = await GetAsync(client, OperatorPaths.SignInStart, accept: "application/json");
        api.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(api)).ShouldBe("unavailable");
    }

    [Fact]
    public async Task Callback_refused_for_an_expired_attestation_redirects_a_navigation_to_closed()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory, assuranceCheckedOn: "2025-01-01");
        using var client = host.CreateOperatorClient();

        using var navigating = await NavigateAsync(client, OperatorPaths.Callback + "?state=x&code=y");
        navigating.StatusCode.ShouldBe(HttpStatusCode.Found);
        LocationOf(navigating).ShouldBe(ConsoleSignIn + "?reason=closed");

        using var api = await GetAsync(client, OperatorPaths.Callback + "?state=x&code=y", accept: "application/json");
        api.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(api)).ShouldBe("forbidden");
    }

    [Fact]
    public async Task Callback_invalid_or_replayed_attempts_and_provider_errors_redirect_to_attempt()
    {
        var subject = NewSubject();
        using var directory = OperatorConsoleTestDirectory.Create();
        var logs = new CapturingLoggerProvider();
        using var host = Host(directory, logs: logs);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        var pending = await host.StartAsync(client);
        using var wrongState = await host.CallbackAsync(
            client, pending, state: "not-the-state", configure: Navigate);
        wrongState.StatusCode.ShouldBe(HttpStatusCode.Found);
        var wrongLocation = LocationOf(wrongState);
        wrongLocation.ShouldBe(ConsoleSignIn + "?reason=attempt");
        wrongLocation.ShouldNotContain(pending.State);

        var pendingProviderError = await host.StartAsync(client);
        using var providerError = await SendCallbackAsync(
            client,
            pendingProviderError,
            $"?error=access_denied&error_description=provider-secret-text&state={Uri.EscapeDataString(pendingProviderError.State)}&code=secret-code-789",
            Navigate);
        providerError.StatusCode.ShouldBe(HttpStatusCode.Found);
        var errorLocation = LocationOf(providerError);
        errorLocation.ShouldBe(ConsoleSignIn + "?reason=attempt");
        errorLocation.ShouldNotContain("provider-secret-text");
        errorLocation.ShouldNotContain("secret-code-789");

        var original = host.TokenResponder;
        host.TokenResponder = _ => throw new HttpRequestException("provider-down-secret");
        var pendingUnavailable = await host.StartAsync(client);
        using var unavailable = await host.CallbackAsync(client, pendingUnavailable, configure: Navigate);
        unavailable.StatusCode.ShouldBe(HttpStatusCode.Found);
        LocationOf(unavailable).ShouldBe(ConsoleSignIn + "?reason=unavailable");
        host.TokenResponder = original;

        var pendingReplay = await host.StartAsync(client);
        using var first = await host.CallbackAsync(client, pendingReplay, actorSubject: subject);
        first.StatusCode.ShouldBe(HttpStatusCode.Found);
        using var replay = await host.CallbackAsync(client, pendingReplay, actorSubject: subject, configure: Navigate);
        replay.StatusCode.ShouldBe(HttpStatusCode.Found);
        LocationOf(replay).ShouldBe(ConsoleSignIn + "?reason=attempt");

        foreach (var entry in logs.Entries)
        {
            foreach (var text in entry.Texts)
            {
                text.ShouldNotContain("provider-secret-text");
                text.ShouldNotContain("secret-code-789");
            }
        }
    }

    [Fact]
    public async Task Callback_refused_for_an_account_that_may_not_sign_in_redirects_to_refused()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        var pendingUnknown = await host.StartAsync(client);
        using var unknown = await host.CallbackAsync(
            client, pendingUnknown, actorSubject: "unknown-account-" + Guid.CreateVersion7().ToString("N"), configure: Navigate);
        unknown.StatusCode.ShouldBe(HttpStatusCode.Found);
        var location = LocationOf(unknown);
        location.ShouldBe(ConsoleSignIn + "?reason=refused");
        location.ShouldNotContain("unknown-account");

        var disabled = NewSubject();
        await host.SeedOperatorAsync(disabled);
        await host.DisableOperatorAsync(disabled);
        var pendingDisabled = await host.StartAsync(client);
        using var disabledResponse = await host.CallbackAsync(
            client, pendingDisabled, actorSubject: disabled, configure: Navigate);
        disabledResponse.StatusCode.ShouldBe(HttpStatusCode.Found);
        LocationOf(disabledResponse).ShouldBe(ConsoleSignIn + "?reason=refused");
        LocationOf(disabledResponse).ShouldNotContain(disabled);
    }

    [Fact]
    public async Task A_non_navigation_and_an_absent_console_keep_the_json_answer()
    {
        var subject = NewSubject();
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        var pending = await host.StartAsync(client);
        using var json = await host.CallbackAsync(
            client, pending, state: "wrong-state", configure: request =>
            {
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
            });
        json.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(json)).ShouldBe("token_invalid");

        using var cors = await host.CallbackAsync(
            client, pending, state: "wrong-state", configure: request =>
            {
                request.Headers.TryAddWithoutValidation("Accept", "text/html");
                request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
            });
        cors.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(cors)).ShouldBe("token_invalid");

        using var noConsole = new OperatorHttpTestHost(fixture);
        await noConsole.SeedOperatorAsync(subject);
        using var plainClient = noConsole.CreateOperatorClient();
        var plainPending = await noConsole.StartAsync(plainClient);
        using var unchanged = await noConsole.CallbackAsync(
            plainClient, plainPending, state: "wrong-state", configure: Navigate);
        unchanged.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(unchanged)).ShouldBe("token_invalid");
    }

    [Fact]
    public async Task The_browser_language_and_a_valid_console_return_path_shape_the_refusal_redirect()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory, assuranceCheckedOn: "2025-01-01");
        using var client = host.CreateOperatorClient();

        using var english = await GetAsync(
            client,
            OperatorPaths.SignInStart + "?returnUrl=" + Uri.EscapeDataString("/internal/operator/console/en/settings"),
            accept: "text/html,application/xhtml+xml",
            mode: "navigate",
            language: "en-US,en;q=0.9");
        english.StatusCode.ShouldBe(HttpStatusCode.Found);
        LocationOf(english).ShouldBe(
            "/internal/operator/console/en/sign-in?reason=closed&returnUrl=%2Finternal%2Foperator%2Fconsole%2Fen%2Fsettings");

        using var offOrigin = await GetAsync(
            client,
            OperatorPaths.SignInStart + "?returnUrl=" + Uri.EscapeDataString("//evil.test/internal/operator/console/"),
            accept: "text/html",
            mode: "navigate",
            language: "vi-VN");
        offOrigin.StatusCode.ShouldBe(HttpStatusCode.Found);
        var location = LocationOf(offOrigin);
        location.ShouldBe(ConsoleSignIn + "?reason=closed");
    }

    [Fact]
    public async Task A_successful_sign_in_returns_to_the_console_path_listed_or_the_console_home()
    {
        var subject = NewSubject();
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        var requested = await host.StartAsync(client, returnUrl: "/internal/operator/console/en/settings");
        using var toConsole = await host.CallbackAsync(client, requested, actorSubject: subject);
        toConsole.StatusCode.ShouldBe(HttpStatusCode.Found);
        toConsole.Headers.Location!.OriginalString.ShouldBe("/internal/operator/console/en/settings");

        var plain = await host.StartAsync(client);
        using var toHome = await host.CallbackAsync(client, plain, actorSubject: subject);
        toHome.StatusCode.ShouldBe(HttpStatusCode.Found);
        toHome.Headers.Location!.OriginalString.ShouldBe("/internal/operator/console/");

        var offOrigin = await host.StartAsync(client, returnUrl: "//evil.test/x");
        using var fallback = await host.CallbackAsync(client, offOrigin, actorSubject: subject);
        fallback.StatusCode.ShouldBe(HttpStatusCode.Found);
        fallback.Headers.Location!.OriginalString.ShouldBe("/internal/operator/console/");

        var session = await host.StartAsync(client, returnUrl: "/internal/operator/session");
        using var listed = await host.CallbackAsync(client, session, actorSubject: subject);
        listed.StatusCode.ShouldBe(HttpStatusCode.Found);
        listed.Headers.Location!.OriginalString.ShouldBe("/internal/operator/session");

        using var noConsole = new OperatorHttpTestHost(fixture);
        await noConsole.SeedOperatorAsync(subject);
        using var plainClient = noConsole.CreateOperatorClient();
        var consolePathWithoutConsole = await noConsole.StartAsync(
            plainClient, returnUrl: "/internal/operator/console/en/settings");
        using var keptConsolePath = await noConsole.CallbackAsync(
            plainClient, consolePathWithoutConsole, actorSubject: subject);
        keptConsolePath.StatusCode.ShouldBe(HttpStatusCode.Found);
        keptConsolePath.Headers.Location!.OriginalString.ShouldBe("/internal/operator/console/en/settings");

        var plainWithoutConsole = await noConsole.StartAsync(plainClient);
        using var toSession = await noConsole.CallbackAsync(plainClient, plainWithoutConsole, actorSubject: subject);
        toSession.StatusCode.ShouldBe(HttpStatusCode.Found);
        toSession.Headers.Location!.OriginalString.ShouldBe("/internal/operator/session");
    }

    private static Dictionary<string, string?> Limits() => new(StringComparer.Ordinal)
    {
        ["EVIDGATE:Identity:RateLimits:LoginLimit"] = "1",
    };

    // The login budget is a row in the shared database keyed on the caller's address, so a budget test needs its own.
    private static IPAddress OwnAddress() => new([198, 18, .. RandomNumberGenerator.GetBytes(2)]);

    private OperatorHttpTestHost Host(
        OperatorConsoleTestDirectory directory,
        Dictionary<string, string?>? extra = null,
        string? operatorConnectionString = null,
        string? assuranceCheckedOn = "2026-10-20",
        bool includeAssurance = true,
        CapturingLoggerProvider? logs = null,
        IPAddress? callerAddress = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Operator:ConsoleDirectory"] = directory.Root,
        };
        if (extra is not null)
        {
            foreach (var pair in extra)
            {
                settings[pair.Key] = pair.Value;
            }
        }

        return new OperatorHttpTestHost(
            fixture,
            extraConfiguration: settings,
            operatorConnectionString: operatorConnectionString,
            assuranceCheckedOn: assuranceCheckedOn,
            includeAssurance: includeAssurance,
            configureServices: services =>
            {
                if (logs is not null)
                {
                    services.AddLogging(logging => logging.AddProvider(logs));
                }

                if (callerAddress is not null)
                {
                    services.AddSingleton<IStartupFilter>(new CallerAddressFilter(callerAddress));
                }
            });
    }

    private static void Navigate(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
    }

    private static Task<HttpResponseMessage> NavigateAsync(HttpClient client, string path) =>
        GetAsync(client, path, accept: "text/html,application/xhtml+xml", mode: "navigate");

    private static async Task<HttpResponseMessage> GetAsync(
        HttpClient client, string path, string? accept, string? mode = null, string? language = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        if (mode is not null)
        {
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", mode);
        }

        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }

        return await client.SendAsync(request, Token);
    }

    private static async Task<HttpResponseMessage> SendCallbackAsync(
        HttpClient client, PendingOperatorSignIn pending, string query, Action<HttpRequestMessage> configure)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/auth/callback" + query);
        request.Headers.Add("Cookie", $"{OperatorSignIn.StateCookieName}={pending.StateCookie}");
        configure(request);
        return await client.SendAsync(request, Token);
    }

    private static string LocationOf(HttpResponseMessage response)
    {
        var location = response.Headers.Location.ShouldNotBeNull().OriginalString;
        location.ShouldStartWith("/internal/operator/console/");
        return location;
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }

    private static string NewSubject() => "operator-" + Guid.CreateVersion7().ToString("N");

    private sealed class CallerAddressFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(nextDelegate => context =>
            {
                context.Connection.RemoteIpAddress = address;

                return nextDelegate(context);
            });

            next(app);
        };
    }
}
