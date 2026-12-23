namespace Evidgate.Evaluation;

/// <summary>
/// How much of the run's pinned suite revision the run planned. Only counts cross: a required member is covered when a
/// planned execution names its case revision and variant.
/// </summary>
/// <param name="SuiteKey">The pinned suite's key, the name <c>required_suites</c> uses.</param>
/// <param name="RequiredMembers">The revision's required members.</param>
/// <param name="CoveredMembers">The required members at least one planned execution covers.</param>
public sealed record SuiteCoverageInput(string SuiteKey, int RequiredMembers, int CoveredMembers);
