using System.Reflection;
using Shouldly;
using Xunit;
using Xunit.v3;

namespace Isolation.Tests.RedTeam;

/// <summary>Keeps the suite from losing an attack silently: by a skip, a missing label or a removed test.</summary>
public sealed class RedTeamMetaTests
{
    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // Test methods per class, not data rows. Raise or lower a number together with the tests it counts.
    private static readonly Dictionary<AttackClass, int> ExpectedCounts = new()
    {
        [AttackClass.ListsAndCursors] = 5,
        [AttackClass.DefinerFunctions] = 16,
        [AttackClass.Files] = 6,
        [AttackClass.ViewerHosts] = 4,
        [AttackClass.ShareLinks] = 4,
        [AttackClass.MachineTokens] = 5,
        [AttackClass.SiblingProjectTokens] = 3,
        // Proven by the covering test below; no attack of this suite repeats it.
        [AttackClass.Operator] = 0,
        [AttackClass.BackgroundWork] = 3,
        [AttackClass.ErrorAnswers] = 4,
        [AttackClass.RevokedAccess] = 3,
    };

    // Tests outside this namespace that already prove part of a class.
    private static readonly (AttackClass Class, Type Type, string Method)[] CoveredElsewhere =
    [
        (AttackClass.Operator, typeof(SupportGrantOperatorRlsTests), nameof(SupportGrantOperatorRlsTests.OperatorRls_GrantOfAnotherOrg_NeverReadsThisOrg)),
    ];

    private static IEnumerable<MethodInfo> RedTeamTestMethods() => typeof(RedTeamMetaTests).Assembly.GetTypes()
        .Where(type => type != typeof(RedTeamMetaTests)
            && type.Namespace is { } name
            && (name == typeof(RedTeamMetaTests).Namespace || name.StartsWith(typeof(RedTeamMetaTests).Namespace + ".", StringComparison.Ordinal)))
        .SelectMany(type => type.GetMethods(Declared))
        .Where(method => method.GetCustomAttribute<FactAttribute>() is not null);

    private static bool IsSkippable(MethodInfo method)
    {
        var fact = method.GetCustomAttribute<FactAttribute>()!;
        return fact.Skip is not null || fact.SkipUnless is not null || fact.SkipWhen is not null || fact.Explicit
            || method.GetCustomAttributes().OfType<IDataAttribute>().Any(data => data.Skip is not null || data.Explicit == true);
    }

    private static string Named(MethodInfo method) => $"{method.DeclaringType!.Name}.{method.Name}";

    [Fact]
    public void EveryRedTeamTest_NamesItsAttackClass() =>
        RedTeamTestMethods().Where(method => method.GetCustomAttribute<AttackAttribute>() is null).Select(Named).ShouldBeEmpty();

    [Fact]
    public void NoRedTeamTest_CanBeSkipped() => RedTeamTestMethods().Where(IsSkippable).Select(Named).ShouldBeEmpty();

    [Fact]
    public void AttackClasses_HoldTheExpectedNumberOfTests()
    {
        var actual = RedTeamTestMethods()
            .Select(method => method.GetCustomAttribute<AttackAttribute>())
            .OfType<AttackAttribute>()
            .CountBy(attack => attack.Class)
            .ToDictionary();

        Enum.GetValues<AttackClass>()
            .Select(attack => $"{attack}: {actual.GetValueOrDefault(attack)}")
            .ShouldBe(Enum.GetValues<AttackClass>().Select(attack => $"{attack}: {ExpectedCounts[attack]}"));
        Enum.GetValues<AttackClass>()
            .Where(attack => ExpectedCounts[attack] == 0 && CoveredElsewhere.All(covered => covered.Class != attack))
            .ShouldBeEmpty("every attack class is attacked here or covered by a named test");
    }

    [Fact]
    public void CoveringTestsElsewhere_StillRun()
    {
        CoveredElsewhere.ShouldNotBeEmpty();
        foreach (var (_, type, name) in CoveredElsewhere)
        {
            var method = type.GetMethod(name, Declared).ShouldNotBeNull($"{type.Name}.{name}");
            method.GetCustomAttribute<FactAttribute>().ShouldNotBeNull($"{Named(method)} is no longer a test");
            IsSkippable(method).ShouldBeFalse($"{Named(method)} can be skipped");
        }
    }
}
