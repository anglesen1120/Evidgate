using Evidgate.Modules.Healing.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The pure decision of an incident's settle: which files the incident ends up linking and which reasons it keeps.
/// The database guard repeats these rules as constraints, so a divergence here would surface there as a refused write.
/// </summary>
public sealed class IncidentContextSettlerTests
{
    private static readonly Guid CapturedDom = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid FoundDom = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid FoundTrace = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly Guid FoundA11y = Guid.Parse("44444444-4444-4444-8444-444444444444");

    private static readonly IncidentContextFiles NoFiles = new(null, null, null);

    private static IncidentLinkedFile Linked(string kind, Guid id) => new(kind, id, "sha256:" + new string('c', 64));

    private static IncidentFileSelection Selection(
        IncidentLinkedFile? trace = null,
        IncidentLinkedFile? dom = null,
        IncidentLinkedFile? a11y = null,
        string[]? missing = null) => new(trace, dom, a11y, missing ?? []);

    [Fact]
    public void Settle_LinkedFile_IsKeptEvenWhenTheCurrentSelectionHoldsAnother()
    {
        var settled = IncidentContextSettler.Settle(
            new IncidentContextFiles(null, CapturedDom, null),
            ["trace_absent", "a11y_absent"],
            Selection(dom: Linked("dom_snapshot", FoundDom)));

        settled.Files.Dom.ShouldBe(CapturedDom);
        settled.Missing.ShouldBe(["a11y_absent", "trace_absent"]);
        settled.State.ShouldBe(IncidentContextState.Partial);
    }

    [Fact]
    public void Settle_FileLinkedOnlyNow_DropsItsReasonAndKeepsTheOthers()
    {
        var settled = IncidentContextSettler.Settle(
            NoFiles,
            ["a11y_pending", "dom_late", "trace_absent"],
            Selection(dom: Linked("dom_snapshot", FoundDom), missing: ["a11y_pending", "trace_absent"]));

        settled.Files.ShouldBe(new IncidentContextFiles(null, FoundDom, null));
        settled.Missing.ShouldBe(["a11y_pending", "trace_absent"]);
        settled.State.ShouldBe(IncidentContextState.Partial);
    }

    [Fact]
    public void Settle_LackingFile_TakesTheReasonOfTheCurrentSelection()
    {
        var settled = IncidentContextSettler.Settle(
            NoFiles,
            ["dom_pending"],
            Selection(missing: ["dom_rejected"]));

        settled.Files.ShouldBe(NoFiles);
        settled.Missing.ShouldBe(["dom_rejected"]);
        settled.State.ShouldBe(IncidentContextState.Partial);
    }

    [Fact]
    public void Settle_LackingFileWithNoCurrentSelection_KeepsItsCapturedReason()
    {
        var settled = IncidentContextSettler.Settle(NoFiles, ["dom_pending", "trace_late"], current: null);

        settled.Files.ShouldBe(NoFiles);
        settled.Missing.ShouldBe(["dom_pending", "trace_late"]);
        settled.State.ShouldBe(IncidentContextState.Partial);
    }

    [Fact]
    public void Settle_LackingFileTheCaptureNeverCodedAsMissing_GainsNoReason()
    {
        var settled = IncidentContextSettler.Settle(
            NoFiles,
            [],
            Selection(missing: ["dom_absent", "a11y_absent", "trace_absent"]));

        settled.Missing.ShouldBeEmpty("a reason the capture never gave would be refused by the database guard");
        settled.State.ShouldBe(IncidentContextState.Complete);
    }

    [Fact]
    public void Settle_NonFileReasons_AreNeverChangedOrDropped()
    {
        var settled = IncidentContextSettler.Settle(
            NoFiles,
            ["locator_absent", "dom_late", "error_text_refused"],
            Selection(
                dom: Linked("dom_snapshot", FoundDom),
                missing: ["locator_dropped", "error_text_absent"]));

        settled.Files.Dom.ShouldBe(FoundDom);
        settled.Missing.ShouldBe(["error_text_refused", "locator_absent"]);
        settled.State.ShouldBe(IncidentContextState.Partial, "a non-file reason keeps the context partial");
    }

    [Fact]
    public void Settle_EveryFileFound_AndNoOtherReason_IsComplete()
    {
        var settled = IncidentContextSettler.Settle(
            NoFiles,
            ["a11y_late", "dom_pending", "trace_absent"],
            Selection(
                trace: Linked("trace", FoundTrace),
                dom: Linked("dom_snapshot", FoundDom),
                a11y: Linked("a11y_snapshot", FoundA11y)));

        settled.Files.ShouldBe(new IncidentContextFiles(FoundTrace, FoundDom, FoundA11y));
        settled.Missing.ShouldBeEmpty();
        settled.State.ShouldBe(IncidentContextState.Complete);
    }

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "locator_absent" }, false)]
    [InlineData(new[] { "dom_rejected" }, false)]
    public void Settle_State_IsCompleteExactlyWhenNothingIsMissing(string[] capturedMissing, bool complete)
    {
        var files = capturedMissing.Contains("dom_rejected", StringComparer.Ordinal)
            ? NoFiles
            : new IncidentContextFiles(FoundTrace, FoundDom, FoundA11y);

        var settled = IncidentContextSettler.Settle(files, capturedMissing, current: null);

        settled.State.ShouldBe(complete ? IncidentContextState.Complete : IncidentContextState.Partial);
        (settled.Missing.Count == 0).ShouldBe(complete);
    }

    [Fact]
    public void SettleRefused_LackingFile_KeepsEveryReasonAndNamesTheRefusal()
    {
        var captured = new IncidentContextFiles(FoundTrace, null, null);

        var settled = IncidentContextSettler.SettleRefused(captured, ["locator_absent", "dom_late", "a11y_pending"]);

        settled.Files.ShouldBe(captured);
        settled.State.ShouldBe(IncidentContextState.Partial);
        settled.Missing.ShouldBe(["a11y_pending", "dom_late", "freeze_refused", "locator_absent"]);
    }

    [Fact]
    public void SettleRefused_AllFilesLinked_AddsNoReason()
    {
        var captured = new IncidentContextFiles(FoundTrace, FoundDom, FoundA11y);

        var settled = IncidentContextSettler.SettleRefused(captured, []);

        settled.State.ShouldBe(IncidentContextState.Complete);
        settled.Missing.ShouldBeEmpty();
    }

    [Fact]
    public void Settle_Reasons_AreSortedOrdinally()
    {
        var settled = IncidentContextSettler.Settle(
            NoFiles,
            ["trace_absent", "alpha_note", "Zeta_note", "dom_absent", "a11y_absent"],
            current: null);

        // Ordinal order puts the upper-case code first; a culture-aware sort would put it behind "alpha_note".
        settled.Missing.ShouldBe(["Zeta_note", "a11y_absent", "alpha_note", "dom_absent", "trace_absent"]);
    }
}
