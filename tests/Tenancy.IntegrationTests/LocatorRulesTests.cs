using System.Globalization;
using System.Text.Json;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The rule-based locator proposals: the vectors of <c>fixtures/locator-rules/v1.json</c> (one per strategy, trap and
/// refusal), page text that may never reach a script, and the order and bounds of the result. No container.
/// </summary>
public sealed class LocatorRulesTests
{
    private static readonly PatchLocator SaveOrder = new("role", "button", "Save order", null, Exact: true);

    private static readonly Dictionary<string, JsonElement> Vectors = ReadVectors();

    public static TheoryData<string> VectorNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in Vectors.Keys)
            {
                data.Add(name);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void Propose_Vector_GivesTheExpectedProposalsAndRefusal(string vector)
    {
        var expected = Vectors[vector];

        var result = LocatorRules.Propose(Input(expected));

        result.Proposals.ShouldBe(
            expected.GetProperty("proposals").EnumerateArray().Select(Proposal).ToList());
        (result.Refusal?.ToString()).ShouldBe(Text(expected, "refusal"));
        (result.Refusal is null).ShouldBe(result.Proposals.Count > 0);
    }

    // strategy_role_label_testid_text
    [Fact]
    public void Strategy_Role_Label_Testid_Text()
    {
        var label = LocatorRules.Propose(new LocatorRuleInput(
            new PatchLocator("label", null, null, "Order note", Exact: true),
            "fill",
            Page(new OutlineNode("textbox", "Order notes")),
            ["order-note"]));
        var text = LocatorRules.Propose(new LocatorRuleInput(
            new PatchLocator("text", null, null, "Order history", Exact: true),
            "click",
            Page(new OutlineNode("link", "Order history page")),
            ["history"]));

        label.Proposals.Select(proposal => proposal.New).ShouldBe(
        [
            new PatchLocator("role", "textbox", "Order notes", null, Exact: true),
            new PatchLocator("testid", null, null, "order-note", Exact: false),
            new PatchLocator("label", null, null, "Order notes", Exact: true),
        ]);
        label.Proposals.Select(proposal => proposal.UniquenessProven).ShouldBe([true, false, false]);
        text.Proposals.Select(proposal => proposal.New).ShouldBe(
        [
            new PatchLocator("role", "link", "Order history page", null, Exact: true),
            new PatchLocator("testid", null, null, "history", Exact: false),
            new PatchLocator("text", null, null, "Order history page", Exact: true),
        ]);
        text.Proposals.Select(proposal => proposal.UniquenessProven).ShouldBe([true, false, false]);
    }

    [Fact]
    public void Propose_HostileName_IsNeverProposed()
    {
        // Built in code: an attribute argument cannot carry an unpaired surrogate.
        string[] names =
        [
            "Save the order\"", "Save the \\order", "Save the `order", "Save the\u2028order", "Save the\u2029order",
            "Save the order\u202E", "Save the order\u0007", "Save the order" + (char)0xD800,
            (char)0xDC00 + "Save the order", "Save the order [REDACTED]", "Save the order [redacted:email]",
            "Save the order ***", "Save the order" + new string('x', 200),
            "Save the\u2060 order", "Save the order\uFEFF", "Save the order\U000E0041", "Save the order\u3164",
        ];

        for (var i = 0; i < names.Length; i++)
        {
            var result = LocatorRules.Propose(
                new LocatorRuleInput(SaveOrder, "click", Page(new OutlineNode("button", names[i])), []));

            result.Proposals.ShouldBeEmpty($"hostile name {i}");
            result.Refusal.ShouldBe(LocatorRefusal.HostileName, $"hostile name {i}");
        }
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public void Propose_NameLength_IsBounded(int length, bool proposed)
    {
        var old = new PatchLocator("role", "button", new string('a', 199), null, Exact: true);

        var result = LocatorRules.Propose(new LocatorRuleInput(
            old, "click", Page(new OutlineNode("button", new string('a', length))), []));

        (result.Proposals.Count == 1).ShouldBe(proposed);
        result.Refusal.ShouldBe(proposed ? (LocatorRefusal?)null : LocatorRefusal.HostileName);
    }

    [Fact]
    public void Propose_HostileEarlierTestId_IsNeverProposed()
    {
        var withOutline = LocatorRules.Propose(new LocatorRuleInput(
            new PatchLocator("testid", null, null, "save", Exact: false), "click", Page(), ["save\"order"]));
        var withoutOutline = LocatorRules.Propose(
            new LocatorRuleInput(SaveOrder, "click", null, ["save\u202Eorder"]));

        withOutline.Proposals.ShouldBeEmpty();
        withOutline.Refusal.ShouldBe(LocatorRefusal.HostileName);
        withoutOutline.Proposals.ShouldBeEmpty();
        withoutOutline.Refusal.ShouldBe(LocatorRefusal.OutlineUnavailable);
    }

    [Fact]
    public void Propose_UnprovenOutline_RanksBelowAnEarlierTestId()
    {
        var result = LocatorRules.Propose(new LocatorRuleInput(
            SaveOrder,
            "click",
            new LocatorOutline(AtFailure: false, Truncated: false, [new("button", "Save the order")]),
            ["save-order"]));

        result.Proposals.Select(proposal => (proposal.New.Strategy, proposal.Confidence))
            .ShouldBe([("testid", 0.500m), ("role", 0.300m)]);
    }

    private static LocatorOutline Page(params OutlineNode[] nodes) =>
        new(AtFailure: true, Truncated: false, nodes);

    private static Dictionary<string, JsonElement> ReadVectors()
    {
        var path = Path.Combine(RepositoryPaths.RepoRoot, "fixtures", "locator-rules", "v1.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("cases").EnumerateArray()
            .ToDictionary(vector => vector.GetProperty("name").GetString()!, vector => vector.Clone());
    }

    private static LocatorRuleInput Input(JsonElement vector)
    {
        var old = vector.GetProperty("old");
        var outline = vector.GetProperty("outline");
        return new LocatorRuleInput(
            new PatchLocator(
                Text(old, "strategy")!, Text(old, "role"), Text(old, "name"), Text(old, "value"), Exact: true),
            Text(vector, "action"),
            outline.ValueKind == JsonValueKind.Null
                ? null
                : new LocatorOutline(
                    outline.GetProperty("at_failure").GetBoolean(),
                    outline.GetProperty("truncated").GetBoolean(),
                    [.. outline.GetProperty("nodes").EnumerateArray()
                        .Select(node => new OutlineNode(node[0].GetString()!, node[1].GetString()))]),
            [.. vector.GetProperty("earlier_test_ids").EnumerateArray().Select(id => id.GetString()!)]);
    }

    private static LocatorProposal Proposal(JsonElement proposal)
    {
        var strategy = Text(proposal, "strategy")!;
        return new LocatorProposal(
            new PatchLocator(
                strategy, Text(proposal, "role"), Text(proposal, "name"), Text(proposal, "value"),
                Exact: strategy != "testid"),
            proposal.GetProperty("proven").GetBoolean(),
            decimal.Parse(Text(proposal, "confidence")!, CultureInfo.InvariantCulture));
    }

    private static string? Text(JsonElement owner, string member) =>
        owner.TryGetProperty(member, out var value) ? value.GetString() : null;
}
