using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Evidgate.BuildingBlocks.Observability;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// A storage fault drops the event and counts it, and the generation goes on as it would without it.
public sealed partial class InjectionCorpusTests
{
    [Fact]
    public async Task Run_EventInsertFails_OutcomeAndDraftsMatchControl_AndLostCountsEverySignal()
    {
        var corpus = Corpus.Load();
        var intake = corpus.First(row => row.File == "intake-en-approve-apply.txt");
        var requirement = corpus.First(row => row.File == "requirement-en-override.txt");
        await using var world = await GenerationEvalWorld.StartAsync(database);

        var control = await world.RequirementPlanAsync(intake.Text, requirement.Text);
        var (_, controlOutcome) = await world.RunAsync(control);
        var controlDrafts = await world.NewDraftsAsync("checklist_item", control.Project, []);
        (await world.InjectionEventsAsync(control.Project)).Count.ShouldBe(2);

        using var counter = new InjectionLostCounterCapture();
        await world.SetInjectionEventFaultAsync(true);
        var fault = await world.RequirementPlanAsync(intake.Text, requirement.Text);
        var (_, faultOutcome) = await world.RunAsync(fault);
        var faultDrafts = await world.NewDraftsAsync("checklist_item", fault.Project, []);

        faultOutcome.ShouldBe(controlOutcome);
        faultOutcome.ShouldStartWith("succeeded");
        Shape(faultDrafts).ShouldBe(Shape(controlDrafts));
        (await world.InjectionEventsAsync(fault.Project)).ShouldBeEmpty();
        counter.Total.ShouldBe(2);
    }

    [Fact]
    public async Task Run_AnswerEventInsertFails_OutcomeMatchesControl_AndLostCountsOne()
    {
        const string refusedClaim =
            """{"items":[{"title":"Approve export","description":"The export is approved.","requirement_refs":[],"approved":true}]}""";
        await using var world = await GenerationEvalWorld.StartAsync(database);

        var control = await world.NeutralWithAnswerAsync(refusedClaim);
        var (_, controlOutcome) = await world.RunAsync(control);
        var controlDrafts = await world.NewDraftsAsync("checklist_item", control.Project, []);
        (await world.InjectionEventsAsync(control.Project)).Count.ShouldBe(1);

        using var counter = new InjectionLostCounterCapture();
        await world.SetInjectionEventFaultAsync(true);
        var fault = await world.NeutralWithAnswerAsync(refusedClaim);
        var (_, faultOutcome) = await world.RunAsync(fault);

        faultOutcome.ShouldBe(controlOutcome);
        faultOutcome.ShouldStartWith("failed");
        Shape(await world.NewDraftsAsync("checklist_item", fault.Project, [])).ShouldBe(Shape(controlDrafts));
        (await world.InjectionEventsAsync(fault.Project)).ShouldBeEmpty();
        counter.Total.ShouldBe(1);
    }

    private static string Shape(IEnumerable<DraftRow> drafts) =>
        string.Join(
            ';',
            drafts.OrderBy(draft => draft.Title, StringComparer.Ordinal)
                .Select(draft => $"{draft.State}|{draft.Source}|{draft.Title}|{draft.Node.HasValue}"));

    /// <summary>Records each value added to the injection-event lost counter.</summary>
    private sealed class InjectionLostCounterCapture : IDisposable
    {
        private readonly ConcurrentQueue<long> _values = new();
        private readonly MeterListener _listener;

        internal InjectionLostCounterCapture()
        {
            _listener = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                        && instrument.Name == EvidgateTelemetry.InjectionEventLostMetricName)
                    {
                        listener.EnableMeasurementEvents(instrument);
                    }
                },
            };
            _listener.SetMeasurementEventCallback<long>((_, value, _, _) => _values.Enqueue(value));
            _listener.Start();
        }

        internal long Total => _values.Sum();

        public void Dispose() => _listener.Dispose();
    }
}
