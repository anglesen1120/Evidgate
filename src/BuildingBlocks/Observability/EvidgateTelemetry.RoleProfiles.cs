using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The role profile text-refusal counters, kept in their own file so the workflow instruments stay readable.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of role profile text refusals, tagged by field and closed reason.</summary>
    public const string RoleTextRefusedMetricName = "role_text_refused_total";

    private static readonly HashSet<string> RoleTextFields = new(StringComparer.Ordinal)
    {
        "name",
        "description",
        "style_instructions",
        "reason",
    };

    private static readonly HashSet<string> RoleTextReasons = new(StringComparer.Ordinal)
    {
        "too_long",
        "invalid_text",
        "secret_value_detected",
    };

    private static readonly Counter<long> RoleTextRefused = EvidgateMeter.Instance.CreateCounter<long>(
        RoleTextRefusedMetricName,
        unit: "{refusal}",
        description: "Role profile text fields refused, tagged by the closed field vocabulary (name, description, style_instructions, reason) and closed reason vocabulary (too_long, invalid_text, secret_value_detected). Never the submitted text, a name or an id.");

    /// <summary>
    /// Counts one refused role profile text field. Both labels are validated against their closed sets, so no
    /// caller-supplied value can become a metric dimension.
    /// </summary>
    /// <param name="field">One of <c>name</c>, <c>description</c>, <c>style_instructions</c> or <c>reason</c>.</param>
    /// <param name="reason">One of <c>too_long</c>, <c>invalid_text</c> or <c>secret_value_detected</c>.</param>
    public static void RecordRoleTextRefused(string field, string reason)
    {
        if (!RoleTextFields.Contains(field))
        {
            throw new ArgumentOutOfRangeException(nameof(field), field, "field is outside the closed role text field vocabulary");
        }

        if (!RoleTextReasons.Contains(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "reason is outside the closed role text refusal vocabulary");
        }

        RoleTextRefused.Add(
            1,
            new KeyValuePair<string, object?>("field", field),
            new KeyValuePair<string, object?>("reason", reason));
    }
}
