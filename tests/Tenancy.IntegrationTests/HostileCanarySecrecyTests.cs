using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC9: a canary planted in a hostile XML report passed through the real parse queue, handler and out-of-process
/// child never reaches logs, activity tags/status traces, metric tags, the task's <c>last_error</c>, the artifact row
/// or any thrown message. The artifact is rejected by the child's DTD guard before its content is parsed.
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
[Trait("Category", "Docker")]
public sealed class HostileCanarySecrecyTests(PostgresTenancyFixture fixture, SeaweedFsStore store, TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CanaryInHostileFile_NeverLeavesTheArtifactBytes()
    {
        var canary = "EVIDGATE-CANARY-" + Guid.NewGuid().ToString("N");
        var body = Encoding.UTF8.GetBytes(
            $"<!DOCTYPE report [<!ENTITY leak \"{canary}\">]><report><value>&leak;</value><!--{canary}--></report>");
        var logs = new CapturingLoggerProvider();
        await using var world = await HostileParseWorld.StartAsync(
            fixture,
            store,
            hosts,
            configureServices: services => services.AddLogging(
                builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));

        var artifactId = await world.SeedReadyArtifactAsync(world.Org, world.Project, body);
        var taskId = await world.EnqueueParseAsync(world.Org, artifactId, older: false);

        var activityTexts = new ConcurrentQueue<string>();
        using var activityListener = ListenToActivities(activityTexts);
        var metricTexts = new ConcurrentQueue<string>();
        using var meterListener = ListenToMetrics(metricTexts);

        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        Exception? thrown = null;
        var processed = 0;
        try
        {
            processed = await consumer.PollOnceAsync(ParseQueueSettings.QueueName, Token);
        }
        catch (Exception exception)
        {
            thrown = exception;
        }

        if (thrown is not null)
        {
            thrown.ToString().ShouldNotContain(canary, Case.Sensitive);
            throw new InvalidOperationException("the canary parse attempt threw unexpectedly", thrown);
        }

        processed.ShouldBe(1);
        (await world.ScalarAsync<string>($"select state from public.artifact where id = '{artifactId:D}'"))
            .ShouldBe("rejected");
        (await world.ScalarAsync<string>($"select failure_code from public.artifact where id = '{artifactId:D}'"))
            .ShouldBe("dtd_prohibited");
        (await world.ScalarAsync<string>($"select state from public.task where id = '{taskId:D}'")).ShouldBe("done");

        var lastError = await world.ScalarAsync<string>(
            $"select coalesce(last_error, '') from public.task where id = '{taskId:D}'");
        lastError.ShouldNotContain(canary, Case.Sensitive);
        var taskRow = await world.ScalarAsync<string>(
            $"select row_to_json(t)::text from public.task t where t.id = '{taskId:D}'");
        taskRow.ShouldNotContain(canary, Case.Sensitive);
        var artifactRow = await world.ScalarAsync<string>(
            $"select row_to_json(a)::text from public.artifact a where a.id = '{artifactId:D}'");
        artifactRow.ShouldNotContain(canary, Case.Sensitive);

        string.Join("\n", logs.Entries.SelectMany(entry => entry.Texts))
            .ShouldNotContain(canary, Case.Sensitive, "no log line or exception may carry the hostile content");
        activityTexts.ShouldNotBeEmpty("the consumer emits task activities to the trace");
        string.Join("\n", activityTexts).ShouldNotContain(canary, Case.Sensitive, "no activity tag or status may carry the hostile content");
        string.Join("\n", metricTexts).ShouldNotContain(canary, Case.Sensitive, "no metric tag may carry the hostile content");
    }

    private static ActivityListener ListenToActivities(ConcurrentQueue<string> texts)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                foreach (var text in ActivityTexts(activity))
                {
                    texts.Enqueue(text);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static MeterListener ListenToMetrics(ConcurrentQueue<string> texts)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meter) => meter.EnableMeasurementEvents(instrument),
        };
        listener.SetMeasurementEventCallback<byte>((instrument, _, tags, _) => RecordMetric(texts, instrument, tags));
        listener.SetMeasurementEventCallback<short>((instrument, _, tags, _) => RecordMetric(texts, instrument, tags));
        listener.SetMeasurementEventCallback<int>((instrument, _, tags, _) => RecordMetric(texts, instrument, tags));
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => RecordMetric(texts, instrument, tags));
        listener.SetMeasurementEventCallback<float>((instrument, _, tags, _) => RecordMetric(texts, instrument, tags));
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) => RecordMetric(texts, instrument, tags));
        listener.SetMeasurementEventCallback<decimal>((instrument, _, tags, _) => RecordMetric(texts, instrument, tags));
        listener.Start();
        return listener;
    }

    private static IEnumerable<string> ActivityTexts(Activity activity)
    {
        yield return activity.DisplayName;
        yield return activity.OperationName;
        yield return activity.Status.ToString();
        if (activity.StatusDescription is not null)
        {
            yield return activity.StatusDescription;
        }

        foreach (var tag in activity.Tags)
        {
            yield return tag.Key;
            yield return tag.Value ?? string.Empty;
        }

        foreach (var pair in activity.Baggage)
        {
            yield return pair.Key;
            yield return pair.Value ?? string.Empty;
        }

        foreach (var item in activity.Events)
        {
            yield return item.Name;
            foreach (var tag in item.Tags)
            {
                yield return tag.Key;
                yield return tag.Value?.ToString() ?? string.Empty;
            }
        }
    }

    private static void RecordMetric(
        ConcurrentQueue<string> target,
        Instrument instrument,
        ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach (var tag in tags)
        {
            target.Enqueue($"{instrument.Meter.Name}/{instrument.Name}:{tag.Key}={tag.Value}");
        }
    }
}
