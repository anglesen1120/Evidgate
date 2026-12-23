using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The built console served by the real operator host on the operator origin only.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorConsoleServingTests(DatabaseFixture fixture)
{
    private const string ConsolePath = "/internal/operator/console";
    private const string Immutable = "private, max-age=31536000, immutable";
    private const string NoStore = "no-store";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("en", "/sign-in")]
    [InlineData("en", "/settings")]
    [InlineData("vi", "/sign-in")]
    [InlineData("vi", "/settings")]
    [InlineData("en", "/some/deep/link")]
    [InlineData("vi", "/some/deep/link")]
    public async Task Operator_host_deep_link_answers_that_locale_document_with_a_fresh_nonce(
        string locale, string route)
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var first = await client.GetAsync($"{ConsolePath}/{locale}{route}", Token);
        using var second = await client.GetAsync($"{ConsolePath}/{locale}{route}", Token);

        foreach (var response in new[] { first, second })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            response.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
            var body = await response.Content.ReadAsStringAsync(Token);
            var nonce = NonceOf(response);
            nonce.ShouldNotBeNullOrEmpty();
            body.ShouldContain($"ngCspNonce=\"{nonce}\"");
            body.ShouldContain($"<html lang=\"{locale}\">");
            body.ShouldNotContain("__CSP_NONCE__");
            AssertSecurityHeaders(response, nonce);
            response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        }

        NonceOf(first).ShouldNotBe(NonceOf(second));
    }

    [Theory]
    [InlineData("/internal/operator/console", "/internal/operator/console/vi/")]
    [InlineData("/internal/operator/console/", "/internal/operator/console/vi/")]
    [InlineData("/internal/operator/console/sign-in", "/internal/operator/console/vi/sign-in")]
    [InlineData("/internal/operator/console/settings?tab=users&name=a%20b",
        "/internal/operator/console/vi/settings?tab=users&name=a%20b")]
    [InlineData("/internal/operator/console/en", "/internal/operator/console/en/")]
    [InlineData("/internal/operator/console/vi", "/internal/operator/console/vi/")]
    public async Task A_path_without_a_locale_redirects_to_the_same_path_under_the_default_locale(
        string requested, string expected)
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync(requested, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Found);
        response.Headers.Location!.OriginalString.ShouldBe(expected);
        response.Headers.Location!.IsAbsoluteUri.ShouldBeFalse();
        AssertSecurityHeaders(response, NonceOf(response));

        using var followed = await client.GetAsync(response.Headers.Location, Token);
        followed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await followed.Content.ReadAsStringAsync(Token))
            .ShouldContain($"<html lang=\"{expected.Split('/')[4]}\">");
    }

    [Theory]
    [InlineData("vi/main-JOOPAYKZ.js", "text/javascript", Immutable)]
    [InlineData("vi/styles-EL7W4UZS.css", "text/css", Immutable)]
    [InlineData("vi/chunk-CXulmY_Z.js", "text/javascript", Immutable)]
    [InlineData("en/media/Inter-latin-variable-NRMW37G5.woff2", "font/woff2", Immutable)]
    [InlineData("en/theme-init.js", "text/javascript", NoStore)]
    [InlineData("vi/fonts-licences/Inter-OFL.txt", "text/plain", NoStore)]
    public async Task A_file_is_served_with_its_type_and_cache_policy(
        string relative, string contentType, string cacheControl)
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync($"{ConsolePath}/{relative}", Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe(contentType);
        response.Headers.CacheControl!.ToString().ShouldBe(CacheControlHeaderValue.Parse(cacheControl).ToString());
        AssertSecurityHeaders(response, NonceOf(response));
        var expected = await File.ReadAllBytesAsync(Path.Combine(directory.Root, relative), Token);
        (await response.Content.ReadAsByteArrayAsync(Token)).ShouldBe(expected);
    }

    [Fact]
    public async Task The_document_addressed_by_name_answers_with_the_nonce_and_no_store()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync($"{ConsolePath}/en/index.html", Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var nonce = NonceOf(response);
        (await response.Content.ReadAsStringAsync(Token)).ShouldContain($"ngCspNonce=\"{nonce}\"");
    }

    [Theory]
    [InlineData("vi/missing-ABCD1234.js")]
    [InlineData("en/missing-ABCD1234.css")]
    [InlineData("en/media/missing-ABCD1234.woff2")]
    [InlineData("vi/theme-init.js/extra.txt")]
    public async Task A_missing_file_with_an_extension_answers_404(string relative)
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync($"{ConsolePath}/{relative}", Token);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task HEAD_answers_the_same_headers_without_a_body()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var page = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"{ConsolePath}/vi/settings"), Token);
        using var asset = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Head, $"{ConsolePath}/vi/main-JOOPAYKZ.js"), Token);

        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        page.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        (await page.Content.ReadAsByteArrayAsync(Token)).ShouldBeEmpty();
        AssertSecurityHeaders(page, NonceOf(page));
        page.Headers.CacheControl!.NoStore.ShouldBeTrue();

        asset.StatusCode.ShouldBe(HttpStatusCode.OK);
        asset.Content.Headers.ContentType!.MediaType.ShouldBe("text/javascript");
        (await asset.Content.ReadAsByteArrayAsync(Token)).ShouldBeEmpty();
        asset.Headers.CacheControl!.ToString().ShouldBe(CacheControlHeaderValue.Parse(Immutable).ToString());
        AssertSecurityHeaders(asset, NonceOf(asset));
    }

    [Fact]
    public async Task Another_host_and_a_spoofed_forwarded_host_get_404_on_page_asset_and_callback()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var wrongHost = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://not-the-operator.evidgate.test", UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        using var spoofed = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://not-the-operator.evidgate.test", UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        foreach (var path in new[]
        {
            $"{ConsolePath}/en/sign-in",
            $"{ConsolePath}/vi/settings",
            $"{ConsolePath}/vi/main-JOOPAYKZ.js",
            $"{ConsolePath}/en/media/Inter-latin-variable-NRMW37G5.woff2",
            ConsolePath,
        })
        {
            using var plain = await wrongHost.GetAsync(path, Token);
            plain.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);

            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Forwarded-Host", "operator.evidgate.test");
            request.Headers.Add("X-Forwarded-Proto", "https");
            using var forwarded = await spoofed.SendAsync(request, Token);
            forwarded.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        using var callback = new HttpRequestMessage(
            HttpMethod.Get, "/internal/operator/auth/callback?state=x&code=y");
        callback.Headers.Add("Sec-Fetch-Mode", "navigate");
        callback.Headers.Add("Accept", "text/html");
        callback.Headers.Add("X-Forwarded-Host", "operator.evidgate.test");
        callback.Headers.Add("X-Forwarded-Proto", "https");
        using var refused = await spoofed.SendAsync(callback, Token);
        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("vi/%2e%2e/canary.txt")]
    [InlineData("vi/..%2Fcanary.txt")]
    [InlineData("vi/%2e%2e%2fcanary.txt")]
    [InlineData("vi/..%5Ccanary.txt")]
    [InlineData("vi/%5c..%5ccanary.txt")]
    [InlineData("vi//canary.txt")]
    [InlineData("vi/./canary.txt")]
    [InlineData("%2e%2e/canary.txt")]
    [InlineData("vi/..%2f..%2fcanary.txt")]
    public async Task Traversal_and_encoded_separators_never_leave_the_locale_directory(string relative)
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var response = await client.GetAsync($"{ConsolePath}/{relative}", Token);

        // A client may canonicalize an encoded dot segment before it is sent; then the locale-less path
        // redirects to the same path under the default locale, which is a 404 and never the canary.
        var body = await response.Content.ReadAsStringAsync(Token);
        body.ShouldNotContain(OperatorConsoleTestDirectory.Canary);
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Found);
        if (response.Headers.Location is { } location)
        {
            location.IsAbsoluteUri.ShouldBeFalse();
            location.OriginalString.ShouldStartWith($"{ConsolePath}/");
            using var followed = await client.GetAsync(location, Token);
            followed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await followed.Content.ReadAsStringAsync(Token))
                .ShouldNotContain(OperatorConsoleTestDirectory.Canary);
        }
        else
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, relative);
        }
    }

    [Fact]
    public async Task A_dot_segment_or_a_file_outside_the_locales_is_never_served()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        foreach (var requested in new[]
        {
            "/internal/operator/console/canary.txt",
            "/internal/operator/console/vi/../canary.txt",
            "/internal/operator/console/en/../canary.txt",
            "/internal/operator/console/en/../../canary.txt",
        })
        {
            using var response = await client.GetAsync(requested, Token);
            var body = await response.Content.ReadAsStringAsync(Token);
            response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Found);
            body.ShouldNotContain(OperatorConsoleTestDirectory.Canary);

            if (response.Headers.Location is { } location)
            {
                location.IsAbsoluteUri.ShouldBeFalse();
                location.OriginalString.ShouldStartWith($"{ConsolePath}/");
                using var followed = await client.GetAsync(location, Token);
                followed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await followed.Content.ReadAsStringAsync(Token))
                    .ShouldNotContain(OperatorConsoleTestDirectory.Canary);
            }
        }
    }

    [Fact]
    public async Task An_absent_directory_answers_404_on_every_console_path_logs_one_warning_and_starts()
    {
        var missing = Path.Combine(Path.GetTempPath(), "evidgate-console-absent-" + Guid.CreateVersion7().ToString("N"));
        var logs = new CapturingLoggerProvider();
        using var host = new OperatorHttpTestHost(
            fixture,
            extraConfiguration: new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Operator:ConsoleDirectory"] = missing,
            },
            configureServices: services => services.AddLogging(logging => logging.AddProvider(logs)));
        using var client = host.CreateOperatorClient();

        foreach (var path in new[]
        {
            $"{ConsolePath}/vi/settings",
            $"{ConsolePath}/en/main-JOOPAYKZ.js",
            "/internal/operator/console/sign-in",
            ConsolePath,
        })
        {
            using var response = await client.GetAsync(path, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        var warnings = logs.Entries
            .Where(entry => entry.Level == LogLevel.Warning
                && entry.Category == typeof(Evidgate.Modules.Identity.Operators.OperatorConsole).FullName)
            .ToArray();
        warnings.ShouldHaveSingleItem().Message.ShouldContain("operator console");
    }

    [Fact]
    public async Task An_incomplete_directory_answers_404_on_every_console_path_and_starts()
    {
        using var directory = OperatorConsoleTestDirectory.Create();
        File.Delete(Path.Combine(directory.Root, "vi", "index.html"));
        using var host = Host(directory);
        using var client = host.CreateOperatorClient();

        using var page = await client.GetAsync($"{ConsolePath}/en/sign-in", Token);
        using var asset = await client.GetAsync($"{ConsolePath}/en/main-JOOPAYKZ.js", Token);
        using var bare = await client.GetAsync(ConsolePath, Token);

        page.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        asset.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        bare.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private OperatorHttpTestHost Host(OperatorConsoleTestDirectory directory) =>
        new(fixture, extraConfiguration: new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Operator:ConsoleDirectory"] = directory.Root,
        });

    private static string NonceOf(HttpResponseMessage response)
    {
        var csp = response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem();
        var match = Regex.Match(csp, @"'nonce-([^']+)'");
        match.Success.ShouldBeTrue($"the CSP carries a nonce: {csp}");
        return match.Groups[1].Value;
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response, string? nonce)
    {
        ArgumentNullException.ThrowIfNull(response);

        var csp = response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem();
        var expected = OperatorConsoleTestDirectory.Template.Replace("{nonce}", nonce, StringComparison.Ordinal);
        csp.ShouldBe(expected);
        response.Headers.GetValues("Referrer-Policy").ShouldHaveSingleItem().ShouldBe("no-referrer");
        response.Headers.GetValues("X-Content-Type-Options").ShouldHaveSingleItem().ShouldBe("nosniff");
    }
}
