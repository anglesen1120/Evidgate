namespace Evidgate.Modules.Usage.Application.GateMetrics;

/// <summary>One clause of a phase gate's definition, quoted verbatim and compared with a stored snapshot value.</summary>
internal sealed record GateMetricClause(
    string Text,
    string Kind,
    string? Comparator,
    decimal? Bar,
    decimal? Observed,
    bool? Result,
    string? Note);

/// <summary>
/// The phase gate clauses as data: G1 and G2 compare their stored metrics against the quoted bars; G3 is present
/// with <c>observed</c>/<c>result</c> null until its producer writes snapshots.
/// </summary>
internal static class GateMetricClauses
{
    private const string Computed = "computed";
    private const string OperatorJudgement = "operator_judgement";

    /// <summary>
    /// The definition of the G2 share, published beside the quoted sentence. The server holds no pull-request
    /// fact, so "without manual edits" is read from the first approval of a lineage.
    /// </summary>
    public const string G2ShareDefinition =
        "Percent of script lineages (project, manual case, case version, environment) first approved in the window "
        + "whose first-approved script had 3 green runs in a row on one build, each green on its first attempt. "
        + "A build is test commit, environment revision, components hash and case revision. Local and fork runs "
        + "do not count, and a later approved script of the lineage does not count for it. Known limits: the run "
        + "origin is declared by the caller, not attested by OIDC; a hand edit made before the first approval "
        + "cannot be detected.";

    /// <summary>The G1 go-when sentence, quoted verbatim.</summary>
    public const string G1Go = "At least 5 external teams use authoring for at least 3 weeks and export or use the test cases";

    /// <summary>The G1 stop signal, quoted verbatim.</summary>
    public const string G1Stop = "Fewer than 3 teams return after week 1";

    /// <summary>The G2 go-when sentence, quoted verbatim.</summary>
    public const string G2Go = "At least 70 % of generated scripts pass 3 of 3 runs on one build without manual edits; at least 3 teams agree to pay";

    /// <summary>The G2 stop signal, quoted verbatim.</summary>
    public const string G2Stop = "Most scripts need manual repair";

    /// <summary>The G3 go-when sentence, quoted verbatim.</summary>
    public const string G3Go = "0 adjudicated false repairs on the 08.8.1 corpus over at least 300 proposals, with the rule-of-three caveat (08.8.2-T2); acceptance rate reported, not gated; threshold stays O6 `[OPEN]`";

    /// <summary>The G3 stop signal, quoted verbatim.</summary>
    public const string G3Stop = "Any false repair whose cause is not understood and fixed";

    /// <summary>Builds the gate's clause rows over the newest snapshot per metric.</summary>
    public static IReadOnlyList<GateMetricClause> For(string gate, IReadOnlyList<GateMetricSnapshotReadRow> latest)
    {
        ArgumentNullException.ThrowIfNull(latest);
        var rows = latest
            .Where(row => string.Equals(row.Gate, gate, StringComparison.Ordinal))
            .GroupBy(row => row.Metric, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        return gate switch
        {
            "g1" => G1(rows),
            "g2" => G2(rows),
            "g3" => G3(rows),
            _ => [],
        };
    }

    private static IReadOnlyList<GateMetricClause> G1(IReadOnlyDictionary<string, GateMetricSnapshotReadRow> rows) =>
    [
        Compare(G1Go, ">=", 5m, Value(rows, "g1_teams_three_weeks"),
            "teams active in three distinct weeks; external teams are not filtered"),
        Compare(G1Go, ">", 0m, Value(rows, "g1_exports"), "recorded exports; either this or use of the test cases"),
        Compare(G1Go, ">", 0m, Value(rows, "g1_usage_share"), "share of test cases in use; either this or exports"),
        Compare(G1Stop, "<", 3m, rows.GetValueOrDefault("g1_weekly_return")?.Numerator,
            "teams that returned after week 1; true means the stop signal is met"),
    ];

    private static IReadOnlyList<GateMetricClause> G2(IReadOnlyDictionary<string, GateMetricSnapshotReadRow> rows) =>
    [
        Compare(G2Go, ">=", 70m, Value(rows, GateMetricVocabulary.G2ThreeOfThreeShare), G2ShareDefinition),
        new(G2Go, OperatorJudgement, ">=", 3m, null, null, "teams that agree to pay"),
        new(G2Stop, OperatorJudgement, null, null, null, null, null),
    ];

    private static IReadOnlyList<GateMetricClause> G3(IReadOnlyDictionary<string, GateMetricSnapshotReadRow> rows) =>
    [
        Compare(G3Go, "=", 0m, Value(rows, "g3_adjudicated_false_repairs"), "adjudicated false repairs"),
        Compare(G3Go, ">=", 300m, Value(rows, "g3_adjudicated_proposals"), "adjudicated proposals"),
        new(G3Go, Computed, null, null, null, null, "threshold_owner_decision_open"),
        new(G3Stop, OperatorJudgement, null, null, null, null, null),
    ];

    private static decimal? Value(IReadOnlyDictionary<string, GateMetricSnapshotReadRow> rows, string metric) =>
        rows.GetValueOrDefault(metric)?.Value;

    private static GateMetricClause Compare(
        string text,
        string comparator,
        decimal bar,
        decimal? observed,
        string note) =>
        new(text, Computed, comparator, bar, observed, observed is null ? null : Holds(comparator, observed.Value, bar), note);

    private static bool Holds(string comparator, decimal observed, decimal bar) => comparator switch
    {
        ">=" => observed >= bar,
        ">" => observed > bar,
        "<=" => observed <= bar,
        "<" => observed < bar,
        "=" => observed == bar,
        "!=" => observed != bar,
        _ => false,
    };
}
