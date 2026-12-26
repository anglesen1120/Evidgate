using System.Diagnostics;
using System.Text.Json;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Hosts.IntegrationTests.AnthropicTestSupport;

namespace Hosts.IntegrationTests;

/// <summary>
/// The adapter against a TLS stub shaped like the documented Messages API: what goes on the wire for the provider itself
/// and for a compatible gateway, and what every answer, refusal and broken exchange comes back as.
/// </summary>
public sealed class AnthropicMessagesProviderTests
{
    private readonly string _key = "provider-key-" + Guid.NewGuid().ToString("N");

    [Theory]
    [InlineData("", null, null, "/v1/messages")]
    [InlineData("inference/go/anthropic/", "bearer", "x-opencode-session", "/inference/go/anthropic/v1/messages")]
    public async Task A_Call_Sends_Only_The_Allowed_Headers_And_Fields(
        string basePath, string? keyHeader, string? sessionHeader, string path)
    {
        await using var stub = await TlsProviderStub.StartAsync((context, _) => TlsProviderStub.SseAsync(context, Stream()));
        await using var services = AnthropicComposition.Compose(stub, _key, basePath, keyHeader, sessionHeader);
        // A current activity would add trace headers to any client that propagates them.
        using var activity = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();

        var result = await services.GetRequiredService<AnthropicMessagesProvider>().InvokeAsync(
            Request(system: "You write checklists."),
            new HealingProviderCall(null, 5000) { SessionId = "0123abcd" },
            TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealingLlmStatuses.Ok);
        var sent = stub.Requests.ShouldHaveSingleItem();
        sent.Method.ShouldBe("POST");
        sent.Path.ShouldBe(path);
        var auth = keyHeader is null ? "x-api-key" : "Authorization";
        string[] expected = ["Host", "Content-Type", "Content-Length", "Accept", "anthropic-version", "User-Agent", auth];
        string[] allowed = sessionHeader is null ? expected : [.. expected, sessionHeader];
        sent.Headers.Keys.Select(name => name.ToUpperInvariant())
            .ShouldBe(allowed.Select(name => name.ToUpperInvariant()), ignoreOrder: true);
        sent.Headers[auth].ShouldBe(keyHeader is null ? _key : "Bearer " + _key);
        sent.Headers["anthropic-version"].ShouldBe(ApiVersion);
        sent.Headers["Accept"].ShouldBe("text/event-stream");
        sent.Headers["Content-Type"].ShouldBe("application/json");
        sent.Headers["User-Agent"].ShouldStartWith("evidgate/");
        if (sessionHeader is not null)
        {
            sent.Headers[sessionHeader].ShouldBe("0123abcd");
        }

        using var body = JsonDocument.Parse(sent.Body);
        body.RootElement.EnumerateObject().Select(property => property.Name)
            .ShouldBe(["model", "max_tokens", "stream", "system", "messages", "output_config"]);
        body.RootElement.GetProperty("max_tokens").GetInt32().ShouldBe(1000, "the model's own limit lowers the ceiling");
        body.RootElement.GetProperty("system").GetString().ShouldBe("You write checklists.");
        var message = body.RootElement.GetProperty("messages").EnumerateArray().ShouldHaveSingleItem();
        message.GetProperty("role").GetString().ShouldBe("user");
        message.GetProperty("content").GetString().ShouldBe("Design the checklist.");
        body.RootElement.GetProperty("output_config").GetRawText().ShouldBe("""{"effort":"low"}""");
    }

    [Theory]
    [InlineData("end_turn", HealingLlmStatuses.Ok, false)]
    [InlineData("max_tokens", HealingLlmStatuses.SchemaViolation, true)]
    [InlineData("model_context_window_exceeded", HealingLlmStatuses.SchemaViolation, true)]
    [InlineData("server_timeout", HealingLlmStatuses.SchemaViolation, true)]
    [InlineData("refusal", HealingLlmStatuses.SchemaViolation, true)]
    [InlineData("schema_enforcement_failed", HealingLlmStatuses.SchemaViolation, false)]
    [InlineData("tool_use", HealingLlmStatuses.Error, true)]
    [InlineData("pause_turn", HealingLlmStatuses.Error, true)]
    [InlineData("stop_sequence", HealingLlmStatuses.Error, true)]
    [InlineData(null, HealingLlmStatuses.Error, true)]
    [InlineData("something_new", HealingLlmStatuses.Error, true)]
    public async Task Every_Stop_Reason_Has_Its_Status_And_Is_Charged_From_The_Usage(string? reason, string status, bool final)
    {
        await using var stub = await TlsProviderStub.StartAsync(
            (context, _) => TlsProviderStub.SseAsync(context, Stream(reason, """{"a":1}""")));
        await using var services = AnthropicComposition.Compose(stub, _key);

        var result = await InvokeAsync(services);

        result.Status.ShouldBe(status);
        result.Final.ShouldBe(final);
        result.Content.ShouldBe(status == HealingLlmStatuses.Ok ? """{"a":1}""" : null);
        result.StopReason.ShouldBe(reason == "something_new" ? "other" : reason, "only documented names are logged");
        // The last value of each count: 100 input (the first event said 0), 20 output, 4 read, 6 written.
        result.Usage.ShouldBe(new HealingLlmUsage(100, 20, 4, 6));
        result.Tokens.ShouldBe(130);
        result.Cost.ShouldBe(0.000420m);
        result.Unbilled.ShouldBeFalse();
    }

    [Theory]
    [InlineData(401, "authentication_error", "synthetic", null, true, true)]
    [InlineData(402, "billing_error", "synthetic", null, true, true)]
    [InlineData(403, "permission_error", "synthetic", null, true, true)]
    [InlineData(429, "rate_limit_error", "synthetic", "enforced_spend_limit_reached", true, true)]
    [InlineData(400, "invalid_request_error", "You have reached your limit", null, true, true)]
    [InlineData(429, "rate_limit_error", "synthetic", null, true, false)]
    [InlineData(400, "invalid_request_error", "bad field", null, true, false)]
    [InlineData(302, "api_error", "synthetic", null, true, false)]
    [InlineData(404, "not_found_error", "synthetic", null, true, false)]
    [InlineData(409, "conflict_error", "synthetic", null, true, false)]
    [InlineData(413, "request_too_large", "synthetic", null, true, false)]
    [InlineData(500, "api_error", "synthetic", null, false, false)]
    [InlineData(502, "api_error", "synthetic", null, false, false)]
    [InlineData(503, "api_error", "synthetic", null, false, false)]
    [InlineData(504, "timeout_error", "synthetic", null, false, false)]
    [InlineData(418, "api_error", "synthetic", null, false, false)]
    public async Task Every_Refusal_Has_Its_Flags_And_Is_Sent_Once(
        int status, string type, string message, string? code, bool unbilled, bool account)
    {
        await using var stub = await TlsProviderStub.StartAsync((context, _) =>
        {
            context.Response.Headers.Location = "/elsewhere";
            return TlsProviderStub.JsonAsync(context, status, Error(type, message, code));
        });
        await using var services = AnthropicComposition.Compose(stub, _key);

        var result = await InvokeAsync(services);

        result.Status.ShouldBe(HealingLlmStatuses.Error);
        result.Unbilled.ShouldBe(unbilled);
        result.ProviderAccount.ShouldBe(account);
        result.Usage.ShouldBeNull();
        result.Cost.ShouldBe(0m);
        stub.Requests.Count.ShouldBe(1, "no refusal without a wait is sent again, and no redirect is followed");
    }

    [Theory]
    [InlineData(429, """{"error":{"error_code":"\ud800"}}""")]
    [InlineData(400, """{"error":{"type":"\ud800"}}""")]
    [InlineData(400, """{"\ud800":1}""")]
    public async Task A_Refusal_Body_No_String_Can_Hold_Is_An_Unbilled_Refusal(int status, string body)
    {
        await using var stub = await TlsProviderStub.StartAsync(
            (context, _) => TlsProviderStub.JsonAsync(context, status, body));
        await using var services = AnthropicComposition.Compose(stub, _key);

        var result = await InvokeAsync(services);

        result.Status.ShouldBe(HealingLlmStatuses.Error);
        result.Unbilled.ShouldBeTrue();
        result.ProviderAccount.ShouldBeFalse();
    }

    [Theory]
    [InlineData(429, "1")]
    [InlineData(529, null)]
    public async Task A_Refusal_With_A_Wait_That_Fits_Is_Sent_Once_More(int status, string? retryAfter)
    {
        await using var stub = await TlsProviderStub.StartAsync((context, call) => call == 1
            ? TlsProviderStub.JsonAsync(context, status, Error("overloaded_error"), retryAfter)
            : TlsProviderStub.SseAsync(context, Stream()));
        await using var services = AnthropicComposition.Compose(stub, _key);
        var clock = Stopwatch.StartNew();

        var result = await InvokeAsync(services);

        result.Status.ShouldBe(HealingLlmStatuses.Ok);
        stub.Requests.Count.ShouldBe(2);
        clock.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(retryAfter is null ? 1.9 : 0.9));
    }

    [Fact]
    public async Task A_Second_Refusal_Is_Not_Sent_A_Third_Time()
    {
        await using var stub = await TlsProviderStub.StartAsync(
            (context, _) => TlsProviderStub.JsonAsync(context, 429, Error("rate_limit_error"), "0"));
        await using var services = AnthropicComposition.Compose(stub, _key);

        var result = await InvokeAsync(services);

        result.Unbilled.ShouldBeTrue();
        stub.Requests.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("100")]
    [InlineData("Fri, 31 Dec 2100 23:59:59 GMT")]
    public async Task A_Wait_That_Does_Not_Fit_The_Deadline_Is_Not_Waited(string retryAfter)
    {
        await using var stub = await TlsProviderStub.StartAsync(
            (context, _) => TlsProviderStub.JsonAsync(context, 429, Error("rate_limit_error"), retryAfter));
        await using var services = AnthropicComposition.Compose(stub, _key);

        var result = await InvokeAsync(services, TimeSpan.FromSeconds(60));

        result.Unbilled.ShouldBeTrue();
        stub.Requests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("lost before the answer")]
    [InlineData("cut mid stream")]
    [InlineData("ended without message_stop")]
    [InlineData("error event")]
    public async Task A_Broken_Exchange_Is_An_Error_With_Unknown_Billing_And_Is_Not_Resent(string fault)
    {
        await using var stub = await TlsProviderStub.StartAsync(async (context, _) =>
        {
            if (fault == "lost before the answer")
            {
                context.Abort();
                return;
            }

            var partial = Event("""{"type":"message_start","message":{"usage":{"input_tokens":9}}}""");
            if (fault == "error event")
            {
                partial += Event(Error("overloaded_error"));
            }

            await TlsProviderStub.SseAsync(context, partial);
            if (fault == "cut mid stream")
            {
                await context.Response.Body.FlushAsync(context.RequestAborted);
                context.Abort();
            }
        });
        await using var services = AnthropicComposition.Compose(stub, _key);

        var result = await InvokeAsync(services);

        result.Status.ShouldBe(HealingLlmStatuses.Error);
        result.Unbilled.ShouldBeFalse();
        result.Usage.ShouldBeNull();
        stub.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_Deadline_Ends_A_Call_The_Provider_Never_Answers()
    {
        await using var stub = await TlsProviderStub.StartAsync(
            (context, _) => Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted));
        await using var services = AnthropicComposition.Compose(stub, _key);

        var result = await InvokeAsync(services, TimeSpan.FromSeconds(1));

        result.Status.ShouldBe(HealingLlmStatuses.Timeout);
        result.Unbilled.ShouldBeFalse();
        stub.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_Caller_Cancelling_Gets_The_Cancellation_Not_A_Result()
    {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var stub = await TlsProviderStub.StartAsync(async (context, _) =>
        {
            await caller.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
        });
        await using var services = AnthropicComposition.Compose(stub, _key);

        await Should.ThrowAsync<OperationCanceledException>(() => services.GetRequiredService<AnthropicMessagesProvider>()
            .InvokeAsync(Request(), caller.Token));
    }

    [Fact]
    public async Task A_Call_Past_Its_Deadline_Or_For_An_Unpriced_Model_Is_Not_Sent()
    {
        await using var stub = await TlsProviderStub.StartAsync((context, _) => TlsProviderStub.SseAsync(context, Stream()));
        await using var services = AnthropicComposition.Compose(stub, _key);
        var adapter = services.GetRequiredService<AnthropicMessagesProvider>();

        await Should.ThrowAsync<HealingLlmNotSentException>(() => InvokeAsync(services, TimeSpan.Zero));
        await Should.ThrowAsync<HealingLlmNotSentException>(
            () => adapter.InvokeAsync(Request("unpriced"), TestContext.Current.CancellationToken));

        stub.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_Certificate_That_Is_Not_Trusted_Means_Nothing_Was_Sent()
    {
        await using var stub = await TlsProviderStub.StartAsync((context, _) => TlsProviderStub.SseAsync(context, Stream()));
        await using var services = AnthropicComposition.Compose(
            stub, _key, transport: HealingLlmConnector.CreateHandler(false, HealingLlmConnector.SystemResolver));

        var refused = await Should.ThrowAsync<HealingLlmNotSentException>(() => InvokeAsync(services));

        refused.ToString().ShouldNotContain(_key);
        stub.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_Key_Reaches_No_Log_Even_At_Trace_And_No_Result()
    {
        var capture = new CapturingLoggerProvider();
        await using var stub = await TlsProviderStub.StartAsync((context, call) => call == 1
            ? TlsProviderStub.SseAsync(context, Stream())
            : TlsProviderStub.JsonAsync(context, 401, Error("authentication_error", "key " + _key)));
        await using var services = AnthropicComposition.Compose(stub, _key, capture: capture);

        var accepted = await InvokeAsync(services);
        var refused = await InvokeAsync(services);

        refused.ProviderAccount.ShouldBeTrue();
        capture.Entries.ShouldContain(log => log.Category.Contains("System.Net.Http", StringComparison.Ordinal));
        capture.Entries.SelectMany(log => log.Texts).ShouldNotContain(text => text.Contains(_key, StringComparison.Ordinal));
        (accepted.ToString() + refused).ShouldNotContain(_key);
    }

    [Theory]
    [InlineData(200, null)]
    [InlineData(401, "not_verified")]
    [InlineData(429, "not_verified")]
    public async Task The_Key_Check_Accepts_A_Key_The_Model_Ran_For(int status, string? refusal)
    {
        await using var stub = await TlsProviderStub.StartAsync((context, _) => status == 200
            ? TlsProviderStub.SseAsync(context, Stream("max_tokens"))
            : TlsProviderStub.JsonAsync(context, status, Error("rate_limit_error"), "0"));
        await using var services = AnthropicComposition.Compose(stub, "stored-key", sessionHeader: "x-opencode-session");

        var verdict = await services.GetRequiredService<AiProviderKeyCheck>()
            .RefusalAsync("m", _key, TestContext.Current.CancellationToken);

        verdict.ShouldBe(refusal);
        var sent = stub.Requests[0];
        sent.Headers["x-api-key"].ShouldBe(_key, "the candidate is checked, not the stored key");
        sent.Headers["x-opencode-session"].ShouldNotBeNullOrWhiteSpace();
        using var body = JsonDocument.Parse(sent.Body);
        body.RootElement.GetProperty("max_tokens").GetInt32().ShouldBe(16);
    }

    private static Task<HealingLlmResult> InvokeAsync(ServiceProvider services, TimeSpan? within = null) =>
        services.GetRequiredService<AnthropicMessagesProvider>().InvokeAsync(
            Request(),
            new HealingProviderCall(null, null)
            {
                Deadline = within is { } time ? DateTimeOffset.UtcNow + time : null,
            },
            TestContext.Current.CancellationToken);
}
