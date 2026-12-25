using Architecture.Tests.Rules;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// A test that seeds a case whose server id equals the id in the customer's file cannot tell the two apart, so a
/// reader taking the wrong one stays green. No seed in the tests or the migrator may give both the same value.
/// </summary>
public class TestCaseSeedTests
{
    private const string Columns = "insert into public.test_case (id, org_id, annotation_id) ";

    /// <summary>This file spells offending statements on purpose.</summary>
    private const string ThisFile = "tests/Architecture.Tests/TestCaseSeedTests.cs";

    [Theory]
    [InlineData("values ('{id}', '{org}', '{id:D}')")]
    [InlineData("values (uuidv7(), '{org}', uuidv7()), ('{id}', '{org}', '{id}')")]
    [InlineData("values (@id, @org_id, @id)")]
    [InlineData("values (@id, @org_id, @annotation_id)\", (\"id\", caseId), (\"annotation_id\", caseId));")]
    [InlineData("select t.id, t.org_id, t.id from t")]
    [InlineData("overriding system value values (1, 2, 3)")]
    public void Synthetic_Seed_With_One_Value_For_Both_Ids_Is_A_Violation(string rows)
    {
        var found = TestCaseSeedRules.Scan([("Seed.cs", Columns + rows)]);

        found.Statements.ShouldBe(1);
        found.Violations.ShouldHaveSingleItem().ShouldStartWith("Seed.cs: ");
    }

    [Fact]
    public void Synthetic_Rows_Built_Above_The_Statement_Are_Read()
    {
        const string Source = "var rows = $\"('{id}', '{org}', '{id}')\"; Execute(\"" + Columns + "values \" + rows);";

        TestCaseSeedRules.Scan([("Seed.cs", Source)]).Violations.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("values (uuidv7(), '{org}', uuidv7()), ('{a}', '{org}', '{b}')")]
    [InlineData("values ('{Guid.CreateVersion7()}', '{org}', '{Guid.CreateVersion7():D}')")]
    [InlineData("select gen_random_uuid(), o.id, gen_random_uuid() from o")]
    [InlineData("values (@id, @org_id, @annotation_id)\", (\"id\", caseId), (\"annotation_id\", Guid.CreateVersion7()));")]
    public void Synthetic_Seed_With_Two_Values_Is_Not_A_Violation(string rows)
    {
        var found = TestCaseSeedRules.Scan([("Seed.cs", Columns + rows)]);

        found.Statements.ShouldBe(1);
        found.Violations.ShouldBeEmpty();
    }

    [Fact]
    public void Every_Seeded_Case_Gets_Two_Different_Ids()
    {
        var files = SolutionLayout.SourcesOf("tests")
            .Concat(SolutionLayout.SourcesOf("src/Evidgate.Migrator"))
            .Where(file => file.Path != ThisFile);

        var found = TestCaseSeedRules.Scan(files);

        found.Violations.ShouldBeEmpty();
        // A scan that stops finding the statements would be green over nothing.
        found.Statements.ShouldBeGreaterThanOrEqualTo(36);
    }
}
