using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// Why a generation stopped without a further candidate. A closed vocabulary: it is logged and tagged on a metric, so
/// it never carries an id, a locator value or page text.
/// </summary>
internal static class CandidateStop
{
    public const string HealingDisabled = "healing_disabled";
    public const string ContextNotReady = "context_not_ready";
    public const string LabelNotTestDrift = "label_not_test_drift";
    public const string LabelOlderThanContext = "label_older_than_context";
    public const string NoBaseScript = "no_base_script";
    public const string NoLocator = "no_locator";
    public const string OldLocatorNotInScript = "old_locator_not_in_script";
    public const string CandidateCap = "candidate_cap";
    public const string Quota = "quota";

    /// <summary>The reason of a rule refusal.</summary>
    public static string Of(LocatorRefusal refusal) => refusal switch
    {
        LocatorRefusal.OutlineUnavailable => "outline_unavailable",
        LocatorRefusal.OutlineTruncated => "outline_truncated",
        LocatorRefusal.OldLocatorPresent => "old_locator_present",
        LocatorRefusal.NoCloseNode => "no_close_node",
        LocatorRefusal.AmbiguousNodes => "ambiguous_nodes",
        LocatorRefusal.HostileName => "hostile_name",
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "unknown locator refusal"),
    };
}
