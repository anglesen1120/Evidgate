using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Usage.Domain;

/// <summary>The metrics a plan limits: only those with a live enforcement path, each with its one unit.</summary>
internal static class PlanMetrics
{
    internal const string Results = "results";
    internal const string ResultsUnit = "result";
    internal const string AiCredit = "ai_credit";
    internal const string AiCreditUnit = "micro_credit";
    internal const string Month = "month";
}

/// <summary>
/// The content of one plan revision. Both limits are required and finite; zero allows no new use.
/// </summary>
internal sealed partial record PlanTerms(string Label, long Results, long AiCreditMicro)
{
    /// <summary>The largest limit the catalogue stores.</summary>
    internal const long MaxLimit = 1_000_000_000_000_000;

    private const int MaxLabelLength = 120;

    /// <summary>Whether <paramref name="code"/> can name a plan.</summary>
    internal static bool IsCode(string code) => CodePattern().IsMatch(code);

    /// <summary>
    /// The terms of a publish body, <c>{"label":…,"limits":[{"metric","unit","period","limit"}]}</c>, with exactly one
    /// limit for each metric a plan limits.
    /// </summary>
    internal static Result<PlanTerms> Parse(JsonElement body)
    {
        if (!HasExactly(body, "label", "limits")
            || body.GetProperty("label") is not { ValueKind: JsonValueKind.String } labelElement
            || body.GetProperty("limits") is not { ValueKind: JsonValueKind.Array } limits)
        {
            return Result.Failure<PlanTerms>(Error.BadRequest(
                "the request body must be a JSON object with \"label\" and \"limits\"",
                [new ErrorDetail("body", "invalid_json")]));
        }

        var label = labelElement.GetString()!.Trim();
        if (label.Length is 0 or > MaxLabelLength || label.Any(char.IsControl) || !PostgresText.IsStorable(label))
        {
            return Refused("invalid_plan_label", $"label must be 1 to {MaxLabelLength} printable characters", "/label");
        }

        long? results = null;
        long? aiCredit = null;
        foreach (var item in limits.EnumerateArray())
        {
            if (!HasExactly(item, "metric", "unit", "period", "limit"))
            {
                return Refused(
                    "invalid_plan_limit", "each limit names a metric, a unit, a period and a limit", "/limits");
            }

            var metric = Text(item, "metric");
            var unit = metric switch
            {
                PlanMetrics.Results => PlanMetrics.ResultsUnit,
                PlanMetrics.AiCredit => PlanMetrics.AiCreditUnit,
                _ => null,
            };

            if (unit is null)
            {
                return Refused("unknown_plan_metric", "a plan limits results and ai_credit only", "/limits/metric");
            }

            if (Text(item, "unit") != unit || Text(item, "period") != PlanMetrics.Month)
            {
                return Refused(
                    "unknown_plan_unit", $"{metric} is limited in {unit} per {PlanMetrics.Month}", "/limits/unit");
            }

            if (item.GetProperty("limit") is not { ValueKind: JsonValueKind.Number } number
                || !number.TryGetInt64(out var limit)
                || limit is < 0 or > MaxLimit)
            {
                return Refused("invalid_plan_limit", $"limit must be a whole number, 0 to {MaxLimit}", "/limits/limit");
            }

            if (metric == PlanMetrics.Results ? results is not null : aiCredit is not null)
            {
                return Refused("duplicate_plan_limit", $"{metric} is limited twice", "/limits");
            }

            if (metric == PlanMetrics.Results)
            {
                results = limit;
            }
            else
            {
                aiCredit = limit;
            }
        }

        return results is { } r && aiCredit is { } a
            ? Result.Success(new PlanTerms(label, r, a))
            : Refused("plan_limit_missing", "a plan states a limit for results and for ai_credit", "/limits");
    }

    private static Result<PlanTerms> Refused(string code, string message, string field) =>
        Result.Failure<PlanTerms>(Error.Unprocessable(code, message, [new ErrorDetail(field, "invalid")]));

    private static string? Text(JsonElement item, string name) =>
        item.GetProperty(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool HasExactly(JsonElement element, params ReadOnlySpan<string> names)
    {
        if (element.ValueKind != JsonValueKind.Object || element.GetPropertyCount() != names.Length)
        {
            return false;
        }

        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out _))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,62}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
