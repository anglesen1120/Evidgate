using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The HTTP provider's key: an unreadable key refuses before any hold or request, a rotated key is read on the next
/// call, and the key value never reaches a row, a log line or a result.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSpendKeyHandlingTests(PostgresTenancyFixture fixture)
{
    private const string BaseAddress = "http://healing.invalid/";
    private const string Canary = "canary-healing-key-7f3a9c";
    private const string SuccessBody =
        """{"content":"{\"checklist\":[\"open the cart\"]}","tokens":10,"cost":0.0005}""";

    private static readonly string[] GrantOnlyKinds = { "grant" };
    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>
    /// A missing, blank or throwing secret store refuses with healing_unavailable before any reserve entry or provider
    /// request exists; a throwing store's message never carries the secret value.
    /// </summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("blank")]
    [InlineData("throws")]
    public async Task InvokeAsync_HttpKeyUnavailable_RefusesWithHealingUnavailableAndNoHold(string fault)
    {
        var store = fault switch
        {
            "missing" => new TestSecretStore(null),
            "blank" => new TestSecretStore("   "),
            _ => new TestSecretStore(Canary, throws: true),
        };
        var handler = new ScriptedHttpHandler((_, _, _) =>
            Task.FromResult(ScriptedHttpHandler.Json(HttpStatusCode.OK, SuccessBody)));
        await using var world = await StartHttpWorldAsync(store, handler);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(tenant, Request(tenant), TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(result).ShouldBe(HealingLlmRefusals.HealingUnavailable);
        result.Error!.Message.ShouldNotContain(Canary);
        handler.Calls.ShouldBe(0);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).ShouldBe(GrantOnlyKinds);
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.IntentsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
    }

    /// <summary>
    /// The key is resolved on every request, so a secret rotated between calls is presented by the next call without
    /// restarting the gateway.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_RotatedSecret_NextCallPresentsTheNewKey()
    {
        var store = new TestSecretStore("key-one");
        var handler = new ScriptedHttpHandler((_, _, _) =>
            Task.FromResult(ScriptedHttpHandler.Json(HttpStatusCode.OK, SuccessBody)));
        await using var world = await StartHttpWorldAsync(store, handler);
        var tenant = world.Primary;

        var first = await world.InvokeAsync(tenant, Request(tenant), TestContext.Current.CancellationToken);
        first.IsSuccess.ShouldBeTrue();
        first.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);

        store.Value = "key-two";
        var second = await world.InvokeAsync(tenant, Request(tenant), TestContext.Current.CancellationToken);
        second.IsSuccess.ShouldBeTrue();
        second.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);

        handler.Calls.ShouldBe(2);
        handler.Authorizations.Count.ShouldBe(2);
        handler.Authorizations[0].ShouldBe("key-one");
        handler.Authorizations[1].ShouldBe("key-two");
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.CallsAsync(tenant.Org)).Count.ShouldBe(2);
    }

    /// <summary>
    /// The canary key is presented on every request yet appears in no table dump, no captured log line and no result
    /// or error text for a success, a provider error and a timeout.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_CanaryKey_NeverAppearsInDatabaseLogsOrResultText()
    {
        var store = new TestSecretStore(Canary);
        var handler = new ScriptedHttpHandler((_, index, cancellationToken) => index switch
        {
            1 => Task.FromResult(ScriptedHttpHandler.Json(HttpStatusCode.OK, SuccessBody)),
            2 => Task.FromResult(ScriptedHttpHandler.Json(HttpStatusCode.InternalServerError, """{"error":"upstream"}""")),
            _ => WaitForTimeoutAsync(cancellationToken),
        });
        await using var world = await StartHttpWorldAsync(store, handler, TimeSpan.FromMilliseconds(200));
        var tenant = world.Primary;

        using var telemetry = new TelemetryCapture();
        var success = await world.InvokeAsync(tenant, Request(tenant), TestContext.Current.CancellationToken);
        var failure = await world.InvokeAsync(tenant, Request(tenant), TestContext.Current.CancellationToken);
        var timeout = await world.InvokeAsync(tenant, Request(tenant), TestContext.Current.CancellationToken);
        // A throwing store whose message carries the canary must refuse and keep the value out of logs and telemetry.
        store.Throws = true;
        var unavailable = await world.InvokeAsync(tenant, Request(tenant), TestContext.Current.CancellationToken);
        AiSpendTestWorld.ReasonOf(unavailable).ShouldBe(HealingLlmRefusals.HealingUnavailable);
        (unavailable.ToString() ?? string.Empty).ShouldNotContain(Canary);
        (unavailable.Error?.Message ?? string.Empty).ShouldNotContain(Canary);

        success.IsSuccess.ShouldBeTrue();
        success.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
        failure.IsSuccess.ShouldBeTrue();
        failure.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Error);
        timeout.IsSuccess.ShouldBeTrue();
        timeout.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Timeout);
        handler.Calls.ShouldBe(3);
        handler.Authorizations.All(authorization => authorization == Canary).ShouldBeTrue();

        foreach (var result in new[] { success, failure, timeout })
        {
            (result.ToString() ?? string.Empty).ShouldNotContain(Canary);
            (result.Value!.Result.Content ?? string.Empty).ShouldNotContain(Canary);
            (result.Error?.Message ?? string.Empty).ShouldNotContain(Canary);
        }

        world.LogText().ShouldNotContain(Canary);
        (await world.DumpDatabaseTextAsync()).ShouldNotContain(Canary);
        telemetry.Spans.ShouldBeGreaterThan(0, "the listener must have captured the call's spans");
        telemetry.Measurements.ShouldBeGreaterThan(0, "the listener must have captured the refusal measurement");
        foreach (var text in telemetry.Texts)
        {
            text.ShouldNotContain(Canary);
        }
        var rows = await world.CallsAsync(tenant.Org);
        rows.Count.ShouldBe(3);
        rows[0].Status.ShouldBe(HealingLlmStatuses.Ok);
        rows[0].CostMicro.ShouldBe(500);
        rows[1].Status.ShouldBe(HealingLlmStatuses.Error);
        rows[1].CostMicro.ShouldBeNull();
        rows[1].UnavailableReason.ShouldBe("outcome_unknown");
        rows[2].Status.ShouldBe(HealingLlmStatuses.Timeout);
        rows[2].CostMicro.ShouldBeNull();
        rows[2].UnavailableReason.ShouldBe("outcome_unknown");
    }

    /// <summary>Records every activity span and meter measurement started while the case runs, as tag-key=value text.</summary>
    private sealed class TelemetryCapture : IDisposable
    {
        private readonly ActivityListener _activities;
        private readonly MeterListener _metrics;
        private readonly ConcurrentBag<string> _texts = new();
        private int _spans;
        private int _measurements;

        internal TelemetryCapture()
        {
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    _ = Interlocked.Increment(ref _spans);
                    var builder = new StringBuilder(activity.DisplayName).Append(' ');
                    foreach (var tag in activity.TagObjects)
                    {
                        builder.Append(tag.Key).Append('=').Append(tag.Value).Append(' ');
                    }

                    foreach (var ev in activity.Events)
                    {
                        builder.Append("event ").Append(ev.Name).Append(' ');
                        foreach (var tag in ev.Tags)
                        {
                            builder.Append(tag.Key).Append('=').Append(tag.Value).Append(' ');
                        }
                    }

                    _texts.Add(builder.ToString());
                },
            };
            ActivitySource.AddActivityListener(_activities);

            _metrics = new MeterListener
            {
                InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument),
            };
            _metrics.SetMeasurementEventCallback<long>((instrument, _, tags, _) => OnMeasurement(instrument.Name, tags));
            _metrics.SetMeasurementEventCallback<double>((instrument, _, tags, _) => OnMeasurement(instrument.Name, tags));
            _metrics.SetMeasurementEventCallback<float>((instrument, _, tags, _) => OnMeasurement(instrument.Name, tags));
            _metrics.SetMeasurementEventCallback<int>((instrument, _, tags, _) => OnMeasurement(instrument.Name, tags));
            _metrics.Start();
        }

        internal int Spans => Volatile.Read(ref _spans);

        internal int Measurements => Volatile.Read(ref _measurements);

        internal IReadOnlyCollection<string> Texts => _texts.ToArray();

        public void Dispose()
        {
            _metrics.Dispose();
            _activities.Dispose();
        }

        private void OnMeasurement(string name, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            _ = Interlocked.Increment(ref _measurements);
            var builder = new StringBuilder(name).Append(' ');
            foreach (var tag in tags)
            {
                builder.Append(tag.Key).Append('=').Append(tag.Value).Append(' ');
            }

            _texts.Add(builder.ToString());
        }
    }

    private Task<AiSpendTestWorld> StartHttpWorldAsync(
        ISecretProvider secrets,
        HttpMessageHandler handler,
        TimeSpan? attemptTimeout = null) =>
        AiSpendTestWorld.StartAsync(
            _fixture,
            provider: HealingProviderSelection.Http,
            baseAddress: BaseAddress,
            apiKeySecret: SecretNames.HealingLlmApiKey,
            capMicro: 1_000_000,
            secrets: secrets,
            configure: services =>
            {
                if (attemptTimeout is { } timeout)
                {
                    services.Configure<HealingLlmOptions>(options => options.AttemptTimeout = timeout);
                }

                services.AddHttpClient<HttpHealingLlmProvider>()
                    .ConfigureHttpClient(client => client.BaseAddress = new Uri(BaseAddress))
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
            });

    private static HealingLlmRequest Request(AiSpendTestWorld.Tenant tenant) =>
        AiSpendTestWorld.Request(tenant.Project, AiSpendTestWorld.ChecklistSchema);

    private static async Task<HttpResponseMessage> WaitForTimeoutAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return ScriptedHttpHandler.Json(HttpStatusCode.OK, SuccessBody);
    }
}
