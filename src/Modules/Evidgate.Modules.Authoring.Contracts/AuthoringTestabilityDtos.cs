using System.Text.Json.Serialization;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>The answer of <c>GET /v1/projects/{p}/testability</c>: the project's newest measurement, never computed on read.</summary>
/// <param name="Score">0..100; null when no case had an element step; always serialised.</param>
/// <param name="MeasuredAt">When the measurement ran; omitted when the project was never measured.</param>
/// <param name="FormulaVersion">The version of the formula that produced <paramref name="Score"/>.</param>
/// <param name="EvidenceCounts">The evidence the measurement summed.</param>
/// <param name="UnavailableReason"><c>no_evidence</c> when <paramref name="Score"/> is null.</param>
public sealed record ProjectTestabilityDto(
    int? Score,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? MeasuredAt,
    int FormulaVersion,
    TestabilityEvidenceCountsDto EvidenceCounts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UnavailableReason);

/// <summary>The evidence counts of one testability measurement.</summary>
/// <param name="Bound">Steps bound across the newest scripts taken.</param>
/// <param name="NotApplicable">Steps marked not applicable across the newest scripts taken.</param>
/// <param name="Unbound">Steps unbound across the newest scripts taken.</param>
/// <param name="Cases">Cases inside the mean (a bound or unbound step exists).</param>
/// <param name="CasesWithoutElementSteps">Approved cases whose newest script has no element step, excluded from the mean.</param>
public sealed record TestabilityEvidenceCountsDto(
    long Bound,
    long NotApplicable,
    long Unbound,
    long Cases,
    long CasesWithoutElementSteps);
