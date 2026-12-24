using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A tester's file name and note are content: they stay in the rows and answers that show them and reach no log line,
/// Activity tag or event, metric tag or audit row, through upload, attach, a refusal, close, the reads and a download.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ManualResultFilesSecrecyTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    private const string FileMarker = "leak-file-3e9a";
    private const string NoteMarker = "leak-note-3e9a";

    [Fact]
    public async Task FileNameAndNote_StayOutOfLogsTracesMetricsAndAudit()
    {
        var logs = new CapturingLoggerProvider();
        using var telemetry = new TelemetryTexts();
        await using var world = await ManualRunWorld.StartAsync(
            fixture,
            hosts,
            services => services.AddLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)),
            store.Configuration());
        var (runId, runCases) = await ManualResultFilesApi.CreateRunAsync(world, 2);
        var (artifact, completed) = await ManualResultFilesApi.UploadAsync(
            world, runId, runCases[0], fileName: FileMarker + ".png");
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);

        var appended = await AppendAsync(world, runId, runCases[0], artifact);
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        var refused = await AppendAsync(world, runId, runCases[1], artifact);
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, "a file of another run case is refused");
        (refused.ErrorMessage ?? string.Empty).ShouldNotContain(NoteMarker);

        (await world.GetRunAsync(runId)).Status.ShouldBe(HttpStatusCode.OK);
        (await world.CloseRunAsync(runId)).Status.ShouldBe(HttpStatusCode.OK);
        (await ManualOutcomeTestData.SummaryAsync(world, runId)).Status.ShouldBe(HttpStatusCode.OK);
        await world.ExecuteAsync($"update public.artifact set scan_state = 'clean' where id = '{artifact:D}'");
        var download = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/artifacts/{artifact:D}/download-url", world.As(world.Admin));
        download.Status.ShouldBe(HttpStatusCode.OK, download.ErrorMessage);

        // Read what the sinks hold before any query of this test spells a marker: Npgsql traces statement text.
        var captured = logs.Entries.SelectMany(entry => entry.Texts).Concat(telemetry.Texts).ToArray();
        logs.Entries.ShouldNotBeEmpty();
        telemetry.Texts.ShouldNotBeEmpty();
        captured.ShouldNotContain(text => text.Contains(FileMarker, StringComparison.Ordinal));
        captured.ShouldNotContain(text => text.Contains(NoteMarker, StringComparison.Ordinal));
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log a where a.org_id = '{world.Org:D}'")).ShouldBeGreaterThan(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.audit_log a where a.org_id = '{world.Org:D}' and (a::text like '%{FileMarker}%' or a::text like '%{NoteMarker}%')")).ShouldBe(0);
        TestContext.Current.SendDiagnosticMessage(
            $"logs={logs.Entries.Count} telemetry={telemetry.Texts.Length} markers=0");
    }

    private static Task<ApiAnswer> AppendAsync(ManualRunWorld world, Guid runId, Guid runCaseId, Guid artifact) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ManualResultFilesApi.ResultsPath(runId),
            world.As(world.Admin),
            new { run_case_id = runCaseId, status = "failed", note = NoteMarker, artifact_ids = new[] { artifact } },
            NewKey());

    /// <summary>Every Activity name, tag and event and every metric tag of the process while it is alive.</summary>
    private sealed class TelemetryTexts : IDisposable
    {
        private readonly ConcurrentQueue<string> _texts = new();
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters = new();

        internal TelemetryTexts()
        {
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Record,
            };
            ActivitySource.AddActivityListener(_activities);
            _meters.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
            _meters.SetMeasurementEventCallback<long>((instrument, _, tags, _) => Record(instrument.Name, tags));
            _meters.SetMeasurementEventCallback<int>((instrument, _, tags, _) => Record(instrument.Name, tags));
            _meters.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Record(instrument.Name, tags));
            _meters.Start();
        }

        internal string[] Texts => [.. _texts];

        public void Dispose()
        {
            _meters.Dispose();
            _activities.Dispose();
        }

        private void Record(Activity activity)
        {
            _texts.Enqueue(activity.DisplayName);
            foreach (var tag in activity.TagObjects)
            {
                _texts.Enqueue($"{tag.Key}={tag.Value}");
            }

            foreach (var item in activity.Events)
            {
                _texts.Enqueue(item.Name);
                foreach (var tag in item.Tags)
                {
                    _texts.Enqueue($"{tag.Key}={tag.Value}");
                }
            }
        }

        private void Record(string name, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            foreach (var tag in tags)
            {
                _texts.Enqueue($"{name} {tag.Key}={tag.Value}");
            }
        }
    }
}
