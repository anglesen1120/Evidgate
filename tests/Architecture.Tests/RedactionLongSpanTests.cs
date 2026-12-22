using System.Text;
using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// A redactor lives for the whole process, so one payload must not change what it answers for the next. A
/// non-backtracking matcher that had once matched a long span returned a match one character too long, which left a
/// hex run unreadable (dotnet/runtime#138791). The first test is red only when it is the first use of the pipeline
/// in the process: run this class alone to see that.
/// </summary>
public sealed class RedactionLongSpanTests
{
    private static readonly string Key = string.Concat("pass", "word");
    private static readonly string Secret = string.Concat("opaque", "-fixture-text");
    private static readonly string Token = string.Concat("Q7w8E9r0T1y2U3i4", "O5p6A7s8D9f0G1h2");
    private static readonly RedactionPipeline Pipeline = new();

    // Its clock stands still, so no payload runs out of its time budget.
    private static readonly RedactionPipeline Unhurried = new(new FrozenClock());

    [Fact]
    public void Redact_AfterLongSpans_StillCatchesKnownSecrets()
    {
        // The single run goes first: it is the one shape no rule masks before the run finder reads it.
        foreach (var shape in new[] { "single run", "bearer value", "api key", "email", "private key" })
        {
            Pipeline.Redact(LongSpan(shape));

            var hex = Pipeline.Redact(Hex(Key + "=" + Secret) + "!");
            var bearer = Pipeline.Redact("Bearer " + Token + " z");

            hex.Blocked.ShouldBeTrue(shape);
            hex.Report.Findings.ShouldContain(finding => finding.RuleId == "residual_hex", shape);
            bearer.Text.ShouldNotContain(Token, Case.Sensitive, shape);
        }
    }

    [Fact]
    public void Redact_InParallel_AnswersAsItDoesOneAtATime()
    {
        string[] payloads =
        [
            Hex(Key + "=" + Secret) + "!",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Key + "=" + Secret)) + "!",
            "Bearer " + Token + " z",
            Key + "=" + Secret,
            "pass\\x77ord=" + Secret,
            "page.fill('#user', '" + Secret + "')",
            "ordinary text with no secret 0123456789abcdef!",
            string.Concat(Enumerable.Repeat(new string('a', 1023) + "!", 64)),
            LongSpan("single run"),
            LongSpan("bearer value"),
            LongSpan("email"),
        ];
        var expected = payloads.Select(DescribeCompleted).ToArray();

        var matched = new int[payloads.Length];
        var different = 0;
        Parallel.For(0, payloads.Length * 20, new ParallelOptions { MaxDegreeOfParallelism = 8 }, index =>
        {
            var at = index % payloads.Length;
            var answer = Describe(payloads[at]);
            if (answer == expected[at])
            {
                Interlocked.Increment(ref matched[at]);
            }
            else if (!Refused(answer))
            {
                // A match timeout is wall-clock and cannot be faked, and not every refusal it causes names it, so
                // only an answer that lets part of the payload out counts against the threads.
                Interlocked.Increment(ref different);
            }
        });

        different.ShouldBe(0);
        matched.ShouldAllBe(count => count > 0);
    }

    [Fact]
    public void Runs_OnRandomText_FindWhatTheBacktrackingPatternFinds()
    {
        const string Alphabet = "aF09gZ+/_-=! \n\u212A";
        var hex = new System.Text.RegularExpressions.Regex("[0-9A-Fa-f]{10,}");
        var base64 = new System.Text.RegularExpressions.Regex(@"[A-Za-z0-9+/_\-]{7,}");
        var random = new Random(712);
        for (var round = 0; round < 2000; round++)
        {
            // Long stretches of one character class, so runs around both minimum lengths occur.
            var builder = new StringBuilder();
            while (builder.Length < 200)
            {
                var next = Alphabet[random.Next(Alphabet.Length)];
                builder.Append(next, random.Next(1, 13));
            }

            var text = builder.ToString();

            RedactionPipeline.HexRuns(text).ShouldBe(hex.Matches(text).Select(m => (m.Index, m.Length)), text);
            RedactionPipeline.Base64Runs(text).ShouldBe(base64.Matches(text).Select(m => (m.Index, m.Length)), text);
        }
    }

    [Theory]
    [InlineData(9, 0)]
    [InlineData(10, 1)]
    public void HexRuns_AtTheShortestLength_StartAtTenDigits(int digits, int runs) =>
        RedactionPipeline.HexRuns("!" + new string('a', digits)).Count().ShouldBe(runs);

    [Theory]
    [InlineData(6, 0)]
    [InlineData(7, 1)]
    public void Base64Runs_AtTheShortestLength_StartAtSevenCharacters(int characters, int runs) =>
        RedactionPipeline.Base64Runs(new string('z', characters) + "!").Count().ShouldBe(runs);

    private static (string Text, bool Blocked, string Findings) Describe(string payload)
    {
        var outcome = Unhurried.Redact(payload);
        return (outcome.Text, outcome.Blocked, string.Join(";", outcome.Report.Findings));
    }

    // The serial answer to compare with: one in which every match finished in time.
    private static (string Text, bool Blocked, string Findings) DescribeCompleted(string payload)
    {
        var answer = Describe(payload);
        for (var attempt = 1; attempt < 20 && TimedOut(answer); attempt++)
        {
            answer = Describe(payload);
        }

        TimedOut(answer).ShouldBeFalse();
        return answer;
    }

    private static bool TimedOut((string Text, bool Blocked, string Findings) answer) =>
        answer.Findings.Contains("regex_timeout", StringComparison.Ordinal);

    private static bool Refused((string Text, bool Blocked, string Findings) answer) =>
        answer.Text is "" or "***" or "[redacted:regex_timeout]" or "[redacted:private_key]";

    private static string LongSpan(string shape) => shape switch
    {
        "single run" => new string('a', 65_536),
        "bearer value" => "Bearer " + new string('a', 60_000),
        "api key" => "sk-" + new string('a', 60_000),
        "email" => new string('a', 60_000) + "@b.cc",
        _ => "-----" + "BEGIN PRIVATE " + "KEY-----" + new string('a', 60_000),
    };

    private static string Hex(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value));

    private sealed class FrozenClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }
}
