using Evidgate.Modules.Catalog.Application;
using Evidgate.Modules.Catalog.Contracts;
using Shouldly;
using Xunit;

namespace Catalog.UnitTests;

/// <summary>The imported-identity key, storage bounds and the unique-match lookup, without a database.</summary>
public sealed class CaseImportRuleTests
{
    [Fact]
    public void Key_IncludesSuiteInTheHash_SoSameNameInTwoSuitesDiffers()
    {
        var (suiteA, hashA) = CaseImportKey.Of("pytest-junitxml", "suite-a", "same");
        var (suiteB, hashB) = CaseImportKey.Of("pytest-junitxml", "suite-b", "same");

        suiteA.ShouldBe("suite-a");
        suiteB.ShouldBe("suite-b");
        hashA.ShouldNotBe(hashB);
        hashA.ShouldStartWith("sha256:");
    }

    [Fact]
    public void Key_SeparatesMembers_SoConcatenationCollisionsGetDifferentHashes()
    {
        var (suiteOne, hashOne) = CaseImportKey.Of("pytest-junitxml", "ab", "c");
        var (suiteTwo, hashTwo) = CaseImportKey.Of("pytest-junitxml", "a", "bc");

        suiteOne.ShouldBe("ab");
        suiteTwo.ShouldBe("a");
        hashOne.ShouldNotBe(hashTwo);
    }

    [Fact]
    public void Key_TrimsSuiteAndName_AndHashesTheProducer()
    {
        var (suite, hash) = CaseImportKey.Of("pytest-junitxml", " suite ", " name ");
        var (_, same) = CaseImportKey.Of("pytest-junitxml", "suite", "name");
        var (_, otherProducer) = CaseImportKey.Of("jest-json", "suite", "name");

        suite.ShouldBe("suite");
        hash.ShouldBe(same);
        hash.ShouldNotBe(otherProducer);
    }

    [Fact]
    public void IsStorable_RefusesControlCharsBlankUnpairedSurrogatesAndOversize()
    {
        CaseImportLimits.IsStorable("suite", "ok").ShouldBeTrue();
        CaseImportLimits.IsStorable(string.Empty, "ok").ShouldBeTrue();
        CaseImportLimits.IsStorable("suite", new string('n', 512)).ShouldBeTrue();
        CaseImportLimits.IsStorable(new string('s', 512), "ok").ShouldBeTrue();

        CaseImportLimits.IsStorable("suite", "line\nbreak").ShouldBeFalse();
        CaseImportLimits.IsStorable("suite", "tab\tx").ShouldBeFalse();
        CaseImportLimits.IsStorable("suite", "   ").ShouldBeFalse();
        CaseImportLimits.IsStorable("suite", "bad\uD800").ShouldBeFalse();
        CaseImportLimits.IsStorable("suite", "log\u200Bin").ShouldBeFalse();
        CaseImportLimits.IsStorable("su\u202Eite", "ok").ShouldBeFalse();
        CaseImportLimits.IsStorable("suite", new string('n', 513)).ShouldBeFalse();
        CaseImportLimits.IsStorable(new string('s', 513), "ok").ShouldBeFalse();
    }

    [Fact]
    public void NameIndex_TwoCandidatesMatchTwice_OneMatchesOnce()
    {
        var ambiguous = TestNameIndex.Build([("case-1", "dup", "tests/a.py"), ("case-2", "dup", "tests/b.py")]);
        var unique = TestNameIndex.Build([("case-1", "dup", "tests/a.py")]);

        ambiguous.Match(string.Empty, "dup").Count.ShouldBe(2);
        unique.Match(string.Empty, "dup").ShouldBe(["case-1"]);
    }

    [Fact]
    public void NameIndex_ExplicitModulePath_MatchesTheCasesFile()
    {
        var index = TestNameIndex.Build([("case-1", "test_one", "tests/test_payments.py")]);

        index.Match("tests.test_payments", "test_one").ShouldBe(["case-1"]);
        index.Match("tests.other", "test_one").ShouldBeEmpty();
        index.Match(string.Empty, new string('n', 513)).ShouldBeEmpty();
    }
}
