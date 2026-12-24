using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The job-to-pool match: every clause refuses alone with its own code, and the first unmet one wins.</summary>
public sealed class CapabilityMatcherTests
{
    private static readonly JobRequirement Job = new("playwright", "1.55.0", "linux", ProtocolMajor: 1, NeedsCancel: true);

    private static readonly CapabilityDocument Pool = new(
        new ProtocolVersion(1, 0),
        "playwright",
        "1.55.0",
        ["chromium", "linux"],
        new Dictionary<string, bool>(StringComparer.Ordinal) { ["cancel"] = true },
        AdapterMode.Full);

    [Fact]
    public void FullMatch_HasNoUnmetClause() => Match([]).ShouldBeNull();

    [Fact]
    public void EachClauseAlone_RefusesWithItsOwnCode()
    {
        foreach (var clause in Enum.GetValues<CapabilityClause>())
        {
            Match([clause]).ShouldBe(clause);
        }
    }

    [Fact]
    public void SeveralUnmetClauses_AnswerTheFirstInTheFixedOrder()
    {
        var clauses = Enum.GetValues<CapabilityClause>();
        clauses.ShouldBe(
        [
            CapabilityClause.PoolDisabled,
            CapabilityClause.IngestOnly,
            CapabilityClause.ProtocolMajor,
            CapabilityClause.EngineFamily,
            CapabilityClause.EngineVersion,
            CapabilityClause.Platform,
            CapabilityClause.Cancel,
        ]);

        for (var first = 0; first < clauses.Length; first++)
        {
            Match(clauses[first..]).ShouldBe(clauses[first]);
        }
    }

    [Theory]
    [InlineData("Playwright", "1.55.0", "linux", CapabilityClause.EngineFamily)]
    [InlineData("playwright ", "1.55.0", "linux", CapabilityClause.EngineFamily)]
    [InlineData("playwright", "1.55", "linux", CapabilityClause.EngineVersion)]
    [InlineData("playwright", "1.55.00", "linux", CapabilityClause.EngineVersion)]
    [InlineData("playwright", "1.55.0-beta", "linux", CapabilityClause.EngineVersion)]
    [InlineData("playwright", "1.55.0", "Linux", CapabilityClause.Platform)]
    [InlineData("playwright", "1.55.0", "lin", CapabilityClause.Platform)]
    public void Values_AreComparedExactly(string family, string version, string platform, object expected)
    {
        var job = Job with { EngineFamily = family, EngineVersion = version, Platform = platform };

        CapabilityMatcher.FirstUnmet(job, AgentPoolRules.Active, Pool).ShouldBe((CapabilityClause)expected);
    }

    [Fact]
    public void AShorterPoolVersion_DoesNotMatchALongerJobVersion() =>
        CapabilityMatcher.FirstUnmet(Job, AgentPoolRules.Active, Pool with { EngineVersion = "1.55" })
            .ShouldBe(CapabilityClause.EngineVersion);

    [Fact]
    public void AStateThatIsNotExactlyActive_MatchesNothing() =>
        CapabilityMatcher.FirstUnmet(Job, "Active", Pool).ShouldBe(CapabilityClause.PoolDisabled);

    [Fact]
    public void Cancel_IsRequiredOnlyWhenTheJobNeedsIt()
    {
        var silent = Pool with { Supports = new Dictionary<string, bool>(StringComparer.Ordinal) };

        CapabilityMatcher.FirstUnmet(Job, AgentPoolRules.Active, silent).ShouldBe(CapabilityClause.Cancel);
        CapabilityMatcher.FirstUnmet(Job with { NeedsCancel = false }, AgentPoolRules.Active, silent).ShouldBeNull();
    }

    /// <summary>Matches a job against the pool with exactly the named clauses broken.</summary>
    private static CapabilityClause? Match(IReadOnlyCollection<CapabilityClause> broken)
    {
        var job = Job;
        var state = AgentPoolRules.Active;
        var pool = Pool;
        foreach (var clause in broken)
        {
            switch (clause)
            {
                case CapabilityClause.PoolDisabled:
                    state = AgentPoolRules.Disabled;
                    break;
                case CapabilityClause.IngestOnly:
                    pool = pool with { Mode = AdapterMode.IngestOnly };
                    break;
                case CapabilityClause.ProtocolMajor:
                    job = job with { ProtocolMajor = 2 };
                    break;
                case CapabilityClause.EngineFamily:
                    job = job with { EngineFamily = "cypress" };
                    break;
                case CapabilityClause.EngineVersion:
                    job = job with { EngineVersion = "1.56.0" };
                    break;
                case CapabilityClause.Platform:
                    job = job with { Platform = "windows" };
                    break;
                case CapabilityClause.Cancel:
                    pool = pool with { Supports = new Dictionary<string, bool>(StringComparer.Ordinal) { ["cancel"] = false } };
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(broken), clause, "a clause this matrix does not break");
            }
        }

        return CapabilityMatcher.FirstUnmet(job, state, pool);
    }
}
