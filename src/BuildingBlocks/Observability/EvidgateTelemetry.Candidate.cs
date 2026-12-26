using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The locator candidate counters: how many proposals the worker minted and why a generation minted none. An operator
/// watches the refusal mix to see whether the rules, the switch or a quota is holding candidates back.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>
    /// Counter of candidates minted, by the new locator's strategy. Observability cannot reference the Healing module,
    /// so the vocabulary lives here; anything outside it collapses to <c>other</c>. Never an id or a locator value.
    /// </summary>
    public const string HealingCandidateMintedMetricName = "evidgate_healing_candidate_minted_total";

    /// <summary>Counter of generations that stopped before or during minting, by a closed reason.</summary>
    public const string HealingCandidateRejectedMetricName = "evidgate_healing_candidate_rejected_total";

    private static readonly HashSet<string> CandidateStrategies = new(StringComparer.Ordinal)
    {
        "role",
        "label",
        "testid",
        "text",
    };

    private static readonly HashSet<string> CandidateRejectionReasons = new(StringComparer.Ordinal)
    {
        "healing_disabled",
        "context_not_ready",
        "label_not_test_drift",
        "label_older_than_context",
        "no_base_script",
        "no_locator",
        "old_locator_not_in_script",
        "candidate_cap",
        "quota",
        "outline_unavailable",
        "outline_truncated",
        "old_locator_present",
        "no_close_node",
        "ambiguous_nodes",
        "hostile_name",
    };

    private static readonly Counter<long> HealingCandidateMinted = EvidgateMeter.Instance.CreateCounter<long>(
        HealingCandidateMintedMetricName,
        unit: "{candidate}",
        description: "Locator candidates minted, counted once after the transaction commits, by the new locator's closed strategy (role, label, testid, text). Never an id or a locator value.");

    private static readonly Counter<long> HealingCandidateRejected = EvidgateMeter.Instance.CreateCounter<long>(
        HealingCandidateRejectedMetricName,
        unit: "{generation}",
        description: "Candidate generations that stopped with no further candidate, by a closed reason. Never an id, a locator value or page text.");

    /// <summary>Counts one committed candidate.</summary>
    /// <param name="strategy">The new locator's strategy.</param>
    public static void RecordHealingCandidateMinted(string strategy) =>
        HealingCandidateMinted.Add(
            1,
            new KeyValuePair<string, object?>(
                "strategy", CandidateStrategies.Contains(strategy) ? strategy : "other"));

    /// <summary>Counts one generation stop.</summary>
    /// <param name="reason">The closed reason, such as <c>healing_disabled</c> or <c>no_base_script</c>.</param>
    public static void RecordHealingCandidateRejected(string reason) =>
        HealingCandidateRejected.Add(
            1,
            new KeyValuePair<string, object?>("reason", CandidateRejectionReasons.Contains(reason) ? reason : "other"));
}
