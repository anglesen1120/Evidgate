using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The pure parser of a release summary and a failure triage: the closed shape, the citation rule and the number rule,
/// each refusal beside an accepted answer. No database, no host.
/// </summary>
public sealed class AuthoringResultTextOutputTests
{
    private const string Summary = GenerationActionSpec.ReleaseSummarySchemaKey;
    private const string Triage = GenerationActionSpec.FailureTriageSchemaKey;

    private static readonly Lazy<ContractSchemaSet> Schemas =
        new(() => ContractSchemaSet.Load(Path.Combine(RlsExceptionFile.RepositoryRoot, "contracts")));

    // Fact 1 holds 3 and 12, fact 2 holds 7 and 1,000 and 2.5; the labels hold 1 and 2, which never count.
    private static readonly AuthoringLlmInput[] Facts =
    [
        new("fact:1", """{"type":"release","failed":3,"total":12}"""),
        new("fact:2", """{"type":"component","name":"checkout","missing":7,"note":"1,000 rows in 2.5 s"}"""),
    ];

    [Fact]
    public void Parse_SummaryWhoseNumbersAreInCitedFacts_IsAccepted()
    {
        var statements = Parse(Summary, Document(
            Statement("3 of 12 tests failed.", 1),
            Statement("Checkout has 7 results missing after 1,000 rows in 2.5 s.", 2, 1)));

        statements.ShouldNotBeNull();
        statements.Count.ShouldBe(2);
        statements[1].Citations.ShouldBe([2, 1]);
        statements[1].Hypothesis.ShouldBeNull();
        statements[1].NextCheck.ShouldBeNull();
    }

    [Fact]
    public void Parse_TriageObservation_KeepsHypothesisAndNextCheck()
    {
        var statements = Parse(Triage, Document(
            Observation("3 tests failed the same way.", "Read the log of the 7 missing results.", 1, 2)));

        statements.ShouldHaveSingleItem().Hypothesis.ShouldBe("environment");
        statements![0].NextCheck.ShouldBe("Read the log of the 7 missing results.");
    }

    [Fact]
    public void Parse_StatementWithoutCitation_IsRefused()
    {
        Parse(Summary, Document(Statement("Checkout failed.", 1), Statement("Something is wrong.")))
            .ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Parse_CitationOfAFactThatWasNotSent_IsRefused(int number) =>
        Parse(Summary, Document(Statement("Checkout failed.", 1, number))).ShouldBeNull();

    [Theory]
    [InlineData("4 tests failed.")]
    [InlineData("1 test failed.")] // a whole token: 12 and the label "fact:1" do not back it
    [InlineData("2 tests failed.")]
    [InlineData("Took 2 s.")]
    public void Parse_NumberThatNoCitedFactHolds_IsRefused(string text) =>
        Parse(Summary, Document(Statement(text, 1))).ShouldBeNull();

    [Fact]
    public void Parse_NumberOnlyInAnUncitedFact_IsRefused()
    {
        Parse(Summary, Document(Statement("7 results are missing.", 1))).ShouldBeNull();
        Parse(Summary, Document(Statement("7 results are missing.", 2))).ShouldNotBeNull();
    }

    [Fact]
    public void Parse_NumberInNextCheckThatNoCitedFactHolds_IsRefused() =>
        Parse(Triage, Document(Observation("3 tests failed.", "Retry 5 times.", 1))).ShouldBeNull();

    [Theory]
    [InlineData("\u0663 tests failed.")] // Arabic-Indic three
    [InlineData("\uFF13 tests failed.")] // fullwidth three
    [InlineData("\u00B3 tests failed.")] // superscript three
    [InlineData("\u2468 tests failed.")] // circled nine
    [InlineData("\u216B tests failed.")] // Roman numeral twelve
    public void Parse_DigitOfAnotherScript_IsRefused(string text) =>
        Parse(Summary, Document(Statement(text, 1))).ShouldBeNull();

    [Fact]
    public void Parse_NumberThatIsOnlyAListPosition_IsRefused()
    {
        AuthoringLlmInput[] facts = [new("fact:1", "type: release\nreasons[0]: a\nreasons[4]: b\nfailed: 12\n")];

        ResultTextOutput.Parse(Schemas.Value, Summary, Document(Statement("4 tests failed.", 1)), facts).ShouldBeNull();
        ResultTextOutput.Parse(Schemas.Value, Summary, Document(Statement("0 tests failed.", 1)), facts).ShouldBeNull();
        ResultTextOutput.Parse(Schemas.Value, Summary, Document(Statement("12 tests failed.", 1)), facts)
            .ShouldNotBeNull();
    }

    [Theory]
    [InlineData("See https://evil.test/reset to fix it.")]
    [InlineData("See www.evil.test to fix it.")]
    [InlineData("See //evil.test/reset to fix it.")]
    [InlineData("Failed\u202E.")]
    [InlineData("Failed\u0000.")]
    [InlineData("Failed\u001b[31m.")]
    public void Parse_TextThatHoldsAUrlOrAHiddenCharacter_IsRefused(string text)
    {
        Parse(Summary, Document(Statement(text, 1))).ShouldBeNull();
        Parse(Triage, Document(Observation("A test failed.", text, 1))).ShouldBeNull();
        Parse(Triage, Document(Observation("A test failed.", "Check the //button locator.\nThen rerun.", 1)))
            .ShouldNotBeNull();
    }

    [Theory]
    [InlineData("""{"statements":[{"text":"Failed.","citations":[1],"confidence":"high"}]}""")]
    [InlineData("""{"statements":[{"text":"Failed.","citations":[1]}],"title":"Release"}""")]
    [InlineData("""{"statements":[{"text":"Failed.","citations":[1]}],"verdict":"healthy"}""")]
    [InlineData("""{"statements":[{"text":"Failed.","citations":[1],"classification":"locator"}]}""")]
    public void Parse_AnyExtraMember_RefusesTheWholeAnswer(string content) =>
        Parse(Summary, content).ShouldBeNull();

    [Fact]
    public void Parse_TwelveStatements_AreAcceptedAndThirteenRefused()
    {
        Parse(Summary, Document(Repeated(12))).ShouldNotBeNull().Count.ShouldBe(12);
        Parse(Summary, Document(Repeated(13))).ShouldBeNull();
        Parse(Summary, Document()).ShouldBeNull();
    }

    [Fact]
    public void Parse_UnreadableAnswerOrNoFacts_IsRefused()
    {
        var valid = Document(Statement("Checkout failed.", 1));

        Parse(Summary, "not json").ShouldBeNull();
        Parse(Summary, null).ShouldBeNull();
        ResultTextOutput.Parse(Schemas.Value, Summary, valid, []).ShouldBeNull();
        ResultTextOutput.Parse(Schemas.Value, Summary, valid, null).ShouldBeNull();
        Parse(Summary, valid).ShouldNotBeNull();
    }

    private static IReadOnlyList<ResultTextStatement>? Parse(string schemaKey, string? content) =>
        ResultTextOutput.Parse(Schemas.Value, schemaKey, content, Facts);

    private static string Document(params object[] statements) => JsonSerializer.Serialize(new { statements });

    private static object Statement(string text, params int[] citations) => new { text, citations };

    private static object Observation(string text, string nextCheck, params int[] citations) =>
        new { text, citations, hypothesis = "environment", next_check = nextCheck };

    private static object[] Repeated(int count) =>
        [.. Enumerable.Range(0, count).Select(index =>
            Statement("Checkout failed" + new string('!', index + 1), 1))];
}
