using System.Text;
using System.Text.Json;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Pure rules of the incident context capture: cleaning, caps, locator validation, file selection and hashing.</summary>
public sealed class IncidentContextRulesTests
{
    [Fact]
    public void Clean_StripsAnsiControlsAndBidi_KeepsNewlineAndTab()
    {
        var raw = "\x1B[31mError\x1B[0m\nline\t2\r\x00\x7F\u0085\u061C\u202E end\u2066";
        UntrustedErrorText.Clean(raw).ShouldBe("Error\nline\t2 end");
        UntrustedErrorText.Clean("a\x1B]0;title\u0007b").ShouldBe("ab");
        UntrustedErrorText.Clean("a\x1B]0;title\x1B\\b").ShouldBe("ab");
        UntrustedErrorText.Clean(null).ShouldBeEmpty();
    }

    [Fact]
    public void FirstLine_TrimsFirstLineOnly()
    {
        IncidentErrorText.FirstLine("  Error: x  \nCall log").ShouldBe("Error: x");
        IncidentErrorText.FirstLine("  only  ").ShouldBe("only");
        IncidentErrorText.FirstLine(string.Empty).ShouldBeEmpty();
    }

    [Fact]
    public void TruncateUtf8_CutsOnRuneBoundaryAndSetsFlag()
    {
        var exact = new string('a', 8192);
        IncidentErrorText.TruncateUtf8(exact, 8192, out var exactFlag).ShouldBe(exact);
        exactFlag.ShouldBeFalse();

        IncidentErrorText.TruncateUtf8(new string('a', 8193), 8192, out var cutFlag).Length.ShouldBe(8192);
        cutFlag.ShouldBeTrue();

        var euros = new string('\u20AC', 3000);
        var cut = IncidentErrorText.TruncateUtf8(euros, 8192, out var euroFlag);
        euroFlag.ShouldBeTrue();
        Encoding.UTF8.GetByteCount(cut).ShouldBe(8190);
        cut.Length.ShouldBe(2730);
        cut.ShouldNotContain('\uFFFD');
    }

    [Fact]
    public void TruncateRunes_CountsCodePointsNotUtf16Units()
    {
        UntrustedErrorText.TruncateRunes(new string('e', 600), 512).Length.ShouldBe(512);
        var emoji = char.ConvertFromUtf32(0x1F600);
        var cut = UntrustedErrorText.TruncateRunes(string.Concat(Enumerable.Repeat(emoji, 513)), 512);
        cut.ShouldBe(string.Concat(Enumerable.Repeat(emoji, 512)));
        cut.Length.ShouldBe(1024);
    }

    [Theory]
    [InlineData(null, "Absent")]
    [InlineData("", "Absent")]
    [InlineData("   ", "Absent")]
    [InlineData("""{"strategy":"role","value":"button","name":"Save","action":"click","match":"many"}""", "Valid")]
    [InlineData("""{"strategy":"css","value":"#save"}""", "Valid")]
    [InlineData("""{"strategy":"role","value":"button","action":"toMatchAriaSnapshot"}""", "Valid")]
    [InlineData("""{"strategy":"label","value":"Save","match":"none"}""", "Valid")]
    [InlineData("""{"rejected":true}""", "Dropped")]
    [InlineData("""{""", "Dropped")]
    [InlineData("""[1]""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"#a","extra":1}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"#a","strategy":"text"}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":5}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"#a","name":null}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"#a","name":"Save"}""", "Dropped")]
    [InlineData("""{"strategy":"role","value":"Button"}""", "Dropped")]
    [InlineData("""{"strategy":"role","value":""}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"a\tb"}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"a\u001Bb"}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"a\u202Eb"}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"#a","action":"hoverr"}""", "Dropped")]
    [InlineData("""{"strategy":"css","value":"#a","match":"two"}""", "Dropped")]
    [InlineData("""{"strategy":"unknown","value":"#a"}""", "Dropped")]
    public void LocatorParse_ValidatesClosedShape(string? json, string expected)
    {
        IncidentFailedLocatorRules.Parse(json).State.ToString().ShouldBe(expected);
    }

    [Fact]
    public void LocatorParse_RejectsOverCapValues()
    {
        var atCap = new string('x', 512);
        var parsed = IncidentFailedLocatorRules.Parse($$"""{"strategy":"css","value":"{{atCap}}"}""");
        parsed.State.ShouldBe(IncidentLocatorState.Valid);
        parsed.Locator!.Value.Length.ShouldBe(512);

        IncidentFailedLocatorRules.Parse($$"""{"strategy":"css","value":"{{atCap}}x"}""").State
            .ShouldBe(IncidentLocatorState.Dropped);
        IncidentFailedLocatorRules.Parse($$"""{"strategy":"role","value":"button","name":"{{new string('n', 257)}}"}""")
            .State.ShouldBe(IncidentLocatorState.Dropped);
    }

    [Fact]
    public void Selection_LinksNewestReadyBoundArtifact_AndNamesEachMiss()
    {
        var attempt = Guid.CreateVersion7();
        var otherAttempt = Guid.CreateVersion7();
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var older = new IncidentContextArtifact(Guid.CreateVersion7(), "trace", "ready", 1, attempt, Hash('1'), now);
        var newer = new IncidentContextArtifact(Guid.CreateVersion7(), "trace", "ready", 1, attempt, Hash('2'), now.AddSeconds(1));
        var selection = IncidentContextSelection.Select([older, newer], attempt, 1);
        selection.Trace!.Id.ShouldBe(newer.Id);
        selection.Dom.ShouldBeNull();
        selection.A11y.ShouldBeNull();
        selection.Missing.ShouldBe(["dom_absent", "a11y_absent"]);

        IncidentContextSelection.Select(
                [new(Guid.CreateVersion7(), "trace", "ready", 1, null, Hash('3'), now)], attempt, 1)
            .Missing.ShouldContain("trace_late");
        IncidentContextSelection.Select(
                [new(Guid.CreateVersion7(), "trace", "uploaded", 1, attempt, Hash('3'), now)], attempt, 1)
            .Missing.ShouldContain("trace_pending");
        IncidentContextSelection.Select(
                [new(Guid.CreateVersion7(), "trace", "rejected", 1, attempt, Hash('3'), now)], attempt, 1)
            .Missing.ShouldContain("trace_rejected");
        IncidentContextSelection.Select(
                [new(Guid.CreateVersion7(), "trace", "deleted", 1, attempt, Hash('3'), now)], attempt, 1)
            .Missing.ShouldContain("trace_deleted");
        IncidentContextSelection.Select(
                [new(Guid.CreateVersion7(), "dom_snapshot", "ready", 2, otherAttempt, Hash('3'), now)], attempt, 1)
            .Missing.ShouldContain("dom_other_attempt");
        IncidentContextSelection.Select(
                [new(Guid.CreateVersion7(), "a11y_snapshot", "ready", 1, otherAttempt, Hash('3'), now)], attempt, 1)
            .Missing.ShouldContain("a11y_other_attempt");
    }

    [Fact]
    public void Selection_DoesNotLinkOtherAttemptOrOrgRows()
    {
        var attempt = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var selection = IncidentContextSelection.Select(
            [
                new(Guid.CreateVersion7(), "trace", "ready", 1, other, Hash('1'), now.AddSeconds(5)),
                new(Guid.CreateVersion7(), "trace", "ready", 2, null, Hash('2'), now.AddSeconds(6)),
            ],
            attempt, 1);
        selection.Trace.ShouldBeNull();
        selection.Missing.ShouldContain("trace_other_attempt");
    }

    [Fact]
    public void Hash_IsDeterministicOrderIndependentAndSensitiveToEveryInput()
    {
        var caseRevision = Guid.CreateVersion7();
        var suite = Guid.CreateVersion7();
        var environment = Guid.CreateVersion7();
        var fileA = new IncidentLinkedFile("dom_snapshot", Guid.CreateVersion7(), Hash('a'));
        var fileB = new IncidentLinkedFile("trace", Guid.CreateVersion7(), Hash('b'));
        var locator = new IncidentContextLocator("role", "button", "Save", "click");
        IncidentContextBundle Bundle(
            string? text = "Error: x",
            string cls = "other",
            IncidentContextLocator? loc = null,
            IReadOnlyList<IncidentLinkedFile>? files = null) =>
            new(text, false, cls, loc ?? locator, files ?? [fileA, fileB], caseRevision, suite, environment);

        var hash = IncidentContextHash.Compute(Bundle());
        hash.ShouldStartWith("sha256:");
        hash.Length.ShouldBe(71);
        IncidentContextHash.Compute(Bundle()).ShouldBe(hash);
        IncidentContextHash.Compute(Bundle(files: [fileB, fileA])).ShouldBe(hash);
        IncidentContextHash.Compute(Bundle(text: "Error: y")).ShouldNotBe(hash);
        IncidentContextHash.Compute(Bundle(cls: "timeout")).ShouldNotBe(hash);
        IncidentContextHash.Compute(Bundle(loc: locator with { Value = "link" })).ShouldNotBe(hash);
        IncidentContextHash.Compute(Bundle(loc: locator with { Name = null })).ShouldNotBe(hash);
        IncidentContextHash.Compute(Bundle(loc: locator with { Action = "fill" })).ShouldNotBe(hash);
        IncidentContextHash.Compute(Bundle(files: [fileA, fileB with { Checksum = Hash('c') }])).ShouldNotBe(hash);
        IncidentContextHash.Compute(Bundle(files: [fileA])).ShouldNotBe(hash);
        IncidentContextHash.Compute(Bundle(text: null)).ShouldNotBe(hash);
    }

    [Fact]
    public void RedactionReport_MergesFieldsByRuleAndHashIsOrderIndependent()
    {
        var outcome = new RedactionOutcome(
            "[redacted:x]", new RedactionReport(RedactionRules.Version, [new RedactionFinding("email", "payload", 2)]), false);
        var first = new IncidentRedactionReport();
        first.Add("locator_name", outcome);
        first.Add("error_text", outcome);
        var second = new IncidentRedactionReport();
        second.Add("error_text", outcome);
        second.Add("locator_name", outcome);
        first.Hash().ShouldBe(second.Hash());
        first.Hash().ShouldStartWith("sha256:");

        var different = new IncidentRedactionReport();
        different.Add("error_text", outcome);
        different.Hash().ShouldNotBe(first.Hash());
    }

    [Fact]
    public void Build_NamesEveryTextItCouldNotKeep()
    {
        // An encoded credential survives masking and is refused by the second pass.
        var secret = "hunter2" + "hunter2";
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("password=" + secret));
        var refused = Build(
            "Error: note " + encoded,
            JsonSerializer.Serialize(new { strategy = "css", value = "#a " + encoded }));
        refused.ErrorText.ShouldBeNull();
        refused.ErrorTextTruncated.ShouldBeNull();
        refused.OldLocator.ShouldBeNull();
        refused.LocatorStrategy.ShouldBeNull();
        refused.ContextMissing.ShouldContain("error_text_refused");
        refused.ContextMissing.ShouldContain("locator_refused");

        var absent = Build(null, null);
        absent.ErrorText.ShouldBeNull();
        absent.ContextMissing.ShouldContain("error_text_absent");
        absent.ContextMissing.ShouldContain("locator_absent");

        var cut = Build("Error: x\n" + string.Concat(Enumerable.Repeat("line of output\n", 2_000)), null);
        cut.ErrorTextTruncated.ShouldBe(true);
        Encoding.UTF8.GetByteCount(cut.ErrorText.ShouldNotBeNull()).ShouldBeLessThanOrEqualTo(8 * 1024);
        cut.ContextMissing.ShouldNotContain(code => code.StartsWith("error_text", StringComparison.Ordinal));
    }

    private static IncidentContextWrite Build(string? error, string? locator) =>
        IncidentContextBuilder.Build(
            new IncidentContextTarget(
                Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "key", null, Guid.CreateVersion7()),
            new IncidentAttemptFacts("key", 1, error, locator, Guid.CreateVersion7(), Guid.CreateVersion7()),
            [],
            new RedactionPipeline(),
            IncidentFingerprintRegistry.Default);

    private static string Hash(char c) => "sha256:" + new string(c, 64);
}
