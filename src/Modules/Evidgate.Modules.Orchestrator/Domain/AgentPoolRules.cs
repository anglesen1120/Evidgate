using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>The bounds of an agent pool; the table's constraints repeat the per-row ones.</summary>
internal static class AgentPoolRules
{
    internal const string Active = "active";

    internal const string Disabled = "disabled";

    internal const int MaxPerOrg = 50;

    internal const int MaxConcurrencyCap = 100;

    internal const int MaxPoolKeyLength = 64;

    internal static bool IsPoolKey(string? value) =>
        value is not null
        && AsciiShape.IsMatch(value, 1, MaxPoolKeyLength, AsciiShape.LowerAlnumDash, AsciiShape.LowerAlnumDash);

    internal static bool IsConcurrencyCap(int value) => value is >= 1 and <= MaxConcurrencyCap;

    internal static bool IsState(string? value) => value is Active or Disabled;
}
