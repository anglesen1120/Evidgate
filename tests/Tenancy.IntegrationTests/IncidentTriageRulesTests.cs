using System.Text.Json;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Ingestion.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Rule table <c>tr1</c> against its vector file, and which label source may replace which.</summary>
public sealed class IncidentTriageRulesTests
{
    private static readonly JsonDocument Corpus = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(RlsExceptionFile.RepositoryRoot, "fixtures", "triage-rules", "v1.json")));

    [Fact]
    public void rule_triage_table_is_total()
    {
        Corpus.RootElement.GetProperty("version").GetString().ShouldBe(IncidentTriageRules.Version);
        var vectors = Corpus.RootElement.GetProperty("vectors").EnumerateArray()
            .ToDictionary(
                v => (ErrorClass: v.GetProperty("error_class").GetString(), Action: v.GetProperty("locator_action").GetString()),
                v => new IncidentTriageVerdict(v.GetProperty("label").GetString()!, v.GetProperty("rule_id").GetString()!));

        // Every class the capture can store, none and an unknown word, against every kind of action.
        string?[] classes = [.. Words("error_classes"), null, "made_up_class"];
        string?[] actions = [null, "click", "toBeVisible", "madeUpAction"];
        foreach (var errorClass in classes)
        {
            foreach (var action in actions)
            {
                IncidentTriageRules.Evaluate(errorClass, action)
                    .ShouldBe(vectors[(errorClass, action)], $"{errorClass ?? "null"} / {action ?? "null"}");
            }
        }

        vectors.Count.ShouldBe(classes.Length * actions.Length);
    }

    [Fact]
    public void rule_triage_classes_every_known_action()
    {
        var user = Words("user_actions");
        var assertions = Words("assertion_matchers");
        var other = Words("other_actions");
        user.Concat(assertions).Concat(other).Order(StringComparer.Ordinal)
            .ShouldBe(FailedLocator.Actions.Order(StringComparer.Ordinal));

        foreach (var (actions, ruleId) in new[]
                 {
                     (user, "locator_missing_on_action"),
                     (assertions, "locator_missing_on_assertion"),
                     (other, "locator_missing_unclear"),
                 })
        {
            foreach (var action in actions)
            {
                IncidentTriageRules.Evaluate("locator_not_found", action).RuleId.ShouldBe(ruleId, action);
            }
        }
    }

    [Theory]
    [InlineData("rule", "human", true)]
    [InlineData("model", "human", true)]
    [InlineData("rule", "model", true)]
    [InlineData("human", "human", false)]
    public void human_supersedes_rule(string current, string incoming, bool allowed) =>
        IncidentLabelSources.MayReplace(current, incoming).ShouldBe(allowed);

    [Theory]
    [InlineData("human")]
    [InlineData("model")]
    [InlineData("rule")]
    public void rule_never_supersedes_human(string current) =>
        IncidentLabelSources.MayReplace(current, "rule").ShouldBeFalse();

    private static string[] Words(string name) =>
        [.. Corpus.RootElement.GetProperty(name).EnumerateArray().Select(w => w.GetString()!)];
}
