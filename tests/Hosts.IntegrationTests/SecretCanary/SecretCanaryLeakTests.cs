using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// Plants one synthetic value per secret class through its real route, exercises the routes that use it and the
/// error answers, then looks for the value (and its URL, base64 and hex forms) in every place a secret could
/// escape to. Ciphertext and keyed digests never contain the plaintext bytes, so no row or column is exempt:
/// the only exemption is the one response that issues a generated secret, for that secret only.
/// </summary>
[Trait("Category", "Docker")]
[Collection(SecretCanaryCollection.Name)]
public sealed class SecretCanaryLeakTests(PostgresFixture postgres)
{
    /// <summary>The catalog holds well over this many text, json and bytea columns; fewer means the scan went blind.</summary>
    private const int MinimumColumns = 150;


    [Fact]
    public async Task Database_holds_no_canary_in_any_text_json_or_bytea_column()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var (hits, coverage) = await CanaryScan.ScanAsync(world.SuperuserConnectionString, world.Ledger.Canaries, CanaryWorld.Token);

        coverage.Columns.ShouldBeGreaterThanOrEqualTo(MinimumColumns, "the catalog scan must see the whole schema");
        coverage.Tables.ShouldBeGreaterThan(50);
        hits.Select(hit => hit.ToString()).ShouldBeEmpty($"{coverage.Columns} columns in {coverage.Tables} tables were searched");
    }

    [Fact]
    public async Task Captured_logs_carry_no_canary()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var texts = world.Logs.Entries.SelectMany(entry => entry.Texts).ToList();

        texts.Count.ShouldBeGreaterThan(100, "the host logs at Trace level while planting; an empty capture proves nothing");
        CanaryScan.FindInTexts(texts, world.Ledger.Canaries).Distinct().ShouldBeEmpty($"{texts.Count} log texts were searched");
    }

    [Fact]
    public async Task Span_attributes_events_and_names_carry_no_canary()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var texts = world.Signals.SpanTexts;

        texts.Count.ShouldBeGreaterThan(100);
        CanaryScan.FindInTexts(texts, world.Ledger.Canaries).Distinct().ShouldBeEmpty($"{texts.Count} span texts were searched");
    }

    [Fact]
    public async Task Metric_tag_values_carry_no_canary()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var texts = world.Signals.MetricTexts;

        texts.Count.ShouldBeGreaterThan(20);
        CanaryScan.FindInTexts(texts, world.Ledger.Canaries).Distinct().ShouldBeEmpty($"{texts.Count} metric samples were searched");
    }

    [Fact]
    public async Task Every_answer_body_and_header_carries_no_canary_except_the_one_that_issues_it()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var leaks = new List<string>();
        foreach (var reply in world.Ledger.Replies)
        {
            var others = world.Ledger.Canaries.Where(canary => !reply.Issues.Contains(canary.ToString())).ToList();
            leaks.AddRange(CanaryScan.FindInTexts([reply.Body, reply.Headers], others).Distinct().Select(name => $"{reply} carries {name}"));
        }

        world.Ledger.Replies.Count.ShouldBeGreaterThan(60);
        CanaryWorldHolder.Errors(world).Count().ShouldBeGreaterThan(15, "the error answers are part of the surface");
        leaks.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_organisation_audit_feed_carries_no_canary()
    {
        var world = await CanaryWorldHolder.GetAsync(postgres);
        var feed = world.Ledger.Replies.Single(reply => reply.Label == "org audit feed");

        feed.Status.ShouldBe(System.Net.HttpStatusCode.OK, feed.Body);
        feed.Body.ShouldContain("api_token.create", Case.Sensitive, "the feed must hold the rows the plants wrote");
        CanaryScan.FindInTexts([feed.Body], world.Ledger.Canaries).Distinct().ShouldBeEmpty();
    }
}
