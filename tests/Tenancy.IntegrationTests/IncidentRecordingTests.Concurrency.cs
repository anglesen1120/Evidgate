using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// Concurrency, rollback/replay and the planted-secret leak scan of the context capture, on real PostgreSQL.
public sealed partial class IncidentRecordingTests
{
    [Fact]
    public async Task Capture_Two_Concurrent_Handlers_Write_One_Context_One_Audit_And_Same_Hash()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var command = new CaptureIncidentContext(world.Project, world.Plan.RunId, incidentId);

        await using var first = await ContractScope.BeginAsync(world.Api, world.Org);
        var firstResult = await first.Resolve<CaptureIncidentContextHandler>().Handle(command, Ct);
        firstResult.IsSuccess.ShouldBeTrue();
        firstResult.Value.ShouldBe(1);
        var firstDb = first.Resolve<ITenantDb>();
        var holderPid = await firstDb.ScalarAsync<int>("select pg_backend_pid()", null, Ct);
        var hash = await firstDb.ScalarAsync<string>($"select content_hash from public.incident where id = '{incidentId:D}'", null, Ct);
        hash.ShouldNotBeNull();

        // A tenant scope is held per async flow, so the second handler runs in a flow that did not inherit the first.
        var cancellation = Ct;
        Task<int> secondTask;
        using (ExecutionContext.SuppressFlow())
        {
            secondTask = Task.Run(
                async () =>
                {
                    await using var second = await ContractScope.BeginAsync(world.Api, world.Org);
                    var result = await second.Resolve<CaptureIncidentContextHandler>().Handle(command, cancellation);
                    result.IsSuccess.ShouldBeTrue();
                    await second.CommitAsync();
                    return result.Value;
                },
                cancellation);
        }

        await WaitForHolderWaiterAsync(world, holderPid, secondTask);
        await first.CommitAsync();
        (await secondTask).ShouldBe(0);

        (await fixture.ScalarAsync<string>(
            world.Database, $"select content_hash from public.incident where id = '{incidentId:D}'")).ShouldBe(hash);
        (await ContextAuditsAsync(world, incidentId)).ShouldBe(1);
    }

    [Fact]
    public async Task Capture_Rolled_Back_Before_Commit_Then_Rerun_Writes_One_Context_And_Same_Hash()
    {
        await using var world = await StartAsync(1);
        var incidentId = await SeedCapturableIncidentAsync(world);
        var command = new CaptureIncidentContext(world.Project, world.Plan.RunId, incidentId);
        string? hash;
        await using (var rolledBack = await ContractScope.BeginAsync(world.Api, world.Org))
        {
            var result = await rolledBack.Resolve<CaptureIncidentContextHandler>().Handle(command, Ct);
            result.IsSuccess.ShouldBeTrue();
            result.Value.ShouldBe(1);
            hash = await rolledBack.Resolve<ITenantDb>()
                .ScalarAsync<string>($"select content_hash from public.incident where id = '{incidentId:D}'", null, Ct);
            hash.ShouldNotBeNull();
        }

        (await fixture.ScalarAsync<string>(
            world.Database, $"select coalesce(content_hash, '') from public.incident where id = '{incidentId:D}'"))
            .ShouldBe(string.Empty);
        (await ContextAuditsAsync(world, incidentId)).ShouldBe(0);

        await using (var rerun = await ContractScope.BeginAsync(world.Api, world.Org))
        {
            var result = await rerun.Resolve<CaptureIncidentContextHandler>().Handle(command, Ct);
            result.IsSuccess.ShouldBeTrue();
            result.Value.ShouldBe(1);
            await rerun.CommitAsync();
        }

        (await fixture.ScalarAsync<string>(
            world.Database, $"select content_hash from public.incident where id = '{incidentId:D}'")).ShouldBe(hash);
        (await ContextAuditsAsync(world, incidentId)).ShouldBe(1);
    }

    [Fact]
    public async Task Capture_Planted_Secrets_Stay_Out_Of_Columns_Logs_Activities_Metrics_And_Audit()
    {
        var logs = new ContextLogSink();
        await using var world = await StartWithLogsAsync(2, logs);
        var token = "sk-" + "TESTtoken0123456789abcdEFGH";
        var password = "Hunter2" + "Passw0rd";
        var email = "leak.person" + "@" + "example.test";
        var credential = "TESTCRED" + "0123456789ABCDEF";
        var signature = "SIGVALUE" + "0123456789abcdef";
        var url = $"https://storage.example.test/bucket/object?X-Amz-Credential={credential}&X-Amz-Signature={signature}";
        var secrets = new[] { token, password, email, credential, signature, "X-Amz-Signature" };
        var first = await AttemptAsync(world, 0, 1, "failed");
        var second = await AttemptAsync(world, 1, 1, "failed");
        await SeedProducerSlotAsync(world);
        var errorSummary = "Error: expect(locator).toBeVisible() failed\n"
            + $"api token {token}\npassword={password}\ncontact {email}\nsigned {url}";
        var name = $"{token} password={password} {email} {url}";
        var value = $"[data-token='{token}'] password={password} {email} {url}";
        await InsertFinishedEventAsync(
            world, 0, first, errorSummary,
            JsonSerializer.Serialize(new { strategy = "role", value = "button", name, action = "toBeVisible", match = "none" }), 1);
        await InsertFinishedEventAsync(
            world, 1, second, "Error: something failed",
            JsonSerializer.Serialize(new { strategy = "css", value, action = "click", match = "none" }), 2);
        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(2);
        var firstIncident = await IncidentIdOfAttemptAsync(world, first);
        var secondIncident = await IncidentIdOfAttemptAsync(world, second);

        using var telemetry = new ContextTelemetry();
        (await CaptureAsync(world, firstIncident)).ShouldBe(1);
        (await CaptureAsync(world, secondIncident)).ShouldBe(1);
        telemetry.RecordObservableInstruments();

        var rows = await IncidentJsonAsync(world, firstIncident) + await IncidentJsonAsync(world, secondIncident);
        rows.ShouldContain("[redacted:", Case.Sensitive);
        var audits = await fixture.ScalarAsync<string>(
            world.Database,
            $"select coalesce(jsonb_agg(to_jsonb(a)), '[]'::jsonb)::text from public.audit_log a "
            + $"where a.org_id = '{world.Org:D}'");
        var logText = string.Join("\n", logs.Lines);
        var activityText = string.Join("\n", telemetry.Activities);
        var metricText = string.Join("\n", telemetry.Metrics);
        activityText.ShouldContain("CaptureIncidentContext", Case.Sensitive);
        foreach (var secret in secrets)
        {
            rows.ShouldNotContain(secret, Case.Sensitive, "no incident column may carry a planted secret");
            audits.ShouldNotContain(secret, Case.Sensitive, "no audit row may carry a planted secret");
            logText.ShouldNotContain(secret, Case.Sensitive, "no log record may carry a planted secret");
            activityText.ShouldNotContain(secret, Case.Sensitive, "no activity tag or event may carry a planted secret");
            metricText.ShouldNotContain(secret, Case.Sensitive, "no metric tag may carry a planted secret");
        }
    }

    private async Task<Guid> SeedCapturableIncidentAsync(World world)
    {
        var attempt = await AttemptAsync(world, 0, 1, "failed");
        await SeedProducerSlotAsync(world);
        await InsertFinishedEventAsync(
            world, 0, attempt, "Error: expect(locator).toBeVisible() failed",
            """{"strategy":"css","value":"#save","action":"toBeVisible","match":"none"}""", 1);
        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(1);
        return await IncidentIdOfAttemptAsync(world, attempt);
    }

    private Task<long> ContextAuditsAsync(World world, Guid incidentId) =>
        fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'incident.context_captured' "
            + $"and object_type = 'incident' and object_id = '{incidentId:D}'");

    private async Task WaitForHolderWaiterAsync(World world, int holderPid, Task second)
    {
        for (var attempt = 0; attempt < 800; attempt++)
        {
            if (second.IsCompleted)
            {
                throw new InvalidOperationException(
                    second.IsFaulted
                        ? $"the second handler failed instead of waiting: {second.Exception?.GetBaseException().Message}"
                        : "the second handler completed instead of waiting on the row lock");
            }

            var waiting = await fixture.ScalarAsync<long>(
                world.Database,
                "select count(*) from pg_stat_activity a where a.datname = current_database() "
                + $"and a.pid <> {holderPid} and {holderPid} = any(pg_blocking_pids(a.pid))");
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(25, Ct);
        }

        throw new InvalidOperationException($"no backend was observed waiting on the lock held by backend {holderPid}");
    }

    private async Task<World> StartWithLogsAsync(int executions, ILoggerProvider logs)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = hosts.RealResolver(
            database,
            services: services => services.AddLogging(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("incident-leak"));
        var project = await CreateProjectAsync(client, user, org, "incident-leak-probe");
        var plan = await EvaluationPlanSeeder.SeedAsync(fixture, database, org, executions);
        return new World(api, client, database, org, project, plan);
    }

    /// <summary>Captures every log record (formatted text, state pairs and exceptions) while the host runs.</summary>
    private sealed class ContextLogSink : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        internal string[] Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Sink(_lines);

        public void Dispose()
        {
        }

        private sealed class Sink(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lines.Enqueue(formatter(state, exception));
                if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                {
                    foreach (var pair in pairs)
                    {
                        lines.Enqueue(pair.Key + "=" + pair.Value);
                    }
                }

                if (exception is not null)
                {
                    lines.Enqueue(exception.ToString());
                }
            }
        }
    }

    /// <summary>Collects every stopped activity's text and tags and every metric name, value and tag.</summary>
    private sealed class ContextTelemetry : IDisposable
    {
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters;

        internal ContextTelemetry()
        {
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Record,
            };
            ActivitySource.AddActivityListener(_activities);
            _meters = new MeterListener
            {
                InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument),
            };
            _meters.SetMeasurementEventCallback<byte>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<short>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<int>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<long>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<float>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<double>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.SetMeasurementEventCallback<decimal>((instrument, value, tags, _) => RecordMetric(instrument, value, tags));
            _meters.Start();
        }

        internal ConcurrentQueue<string> ActivityValues { get; } = new();

        internal ConcurrentQueue<string> MetricValues { get; } = new();

        internal IReadOnlyList<string> Activities => [.. ActivityValues];

        internal IReadOnlyList<string> Metrics => [.. MetricValues];

        internal void RecordObservableInstruments() => _meters.RecordObservableInstruments();

        public void Dispose()
        {
            _meters.Dispose();
            _activities.Dispose();
        }

        private void Record(Activity activity)
        {
            ActivityValues.Enqueue(activity.DisplayName ?? string.Empty);
            ActivityValues.Enqueue(activity.OperationName ?? string.Empty);
            foreach (var tag in activity.Tags)
            {
                ActivityValues.Enqueue(tag.Key + "=" + tag.Value);
            }

            foreach (var tag in activity.TagObjects)
            {
                ActivityValues.Enqueue(tag.Key + "=" + tag.Value);
            }

            foreach (var item in activity.Events)
            {
                ActivityValues.Enqueue(item.Name ?? string.Empty);
                foreach (var tag in item.Tags)
                {
                    ActivityValues.Enqueue(tag.Key + "=" + tag.Value);
                }
            }

            if (activity.StatusDescription is { } description)
            {
                ActivityValues.Enqueue(description);
            }
        }

        private void RecordMetric<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            MetricValues.Enqueue(instrument.Name);
            MetricValues.Enqueue(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            foreach (var tag in tags)
            {
                MetricValues.Enqueue(tag.Key + "=" + tag.Value);
            }
        }
    }
}
