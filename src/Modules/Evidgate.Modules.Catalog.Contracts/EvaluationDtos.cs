namespace Evidgate.Modules.Catalog.Contracts;

/// <summary>
/// The catalogue facts an evaluation reads about the suite revision a run pinned: the suite's key (the evaluator
/// reports results per suite), whether that revision declares no case at all, which is how a suite that planned
/// nothing is told apart from one whose members were lost, and how many retries its retry policy allows.
/// </summary>
/// <param name="SuiteKey">The <c>suite.slug</c> of the revision's suite.</param>
/// <param name="DeclaredEmpty">True when the revision has no <c>suite_member</c> row.</param>
/// <param name="MaxRetries">The revision's <c>retry_policy.max_retries</c>, never negative; 0 when the policy names none.</param>
public sealed record EvaluationSuite(string SuiteKey, bool DeclaredEmpty, int MaxRetries = 0);

/// <summary>
/// The case behind one test revision, as an evaluation needs it: the id the result row names and the display name it
/// reports under. A revision is the identity an attempt carries, so this is the map from a planned revision to its case.
/// </summary>
/// <param name="CaseId">The <c>test_case.id</c>.</param>
/// <param name="CaseKey">The <c>test_case.name</c>.</param>
public sealed record EvaluationCaseIdentity(Guid CaseId, string CaseKey);

/// <summary>One (case revision, variant hash) pair a run planned to execute, whatever target environment it ran in.</summary>
/// <param name="CaseRevisionId">The <c>test_revision.id</c> the planned execution names.</param>
/// <param name="VariantHash">The planned execution's <c>variant_hash</c> (<c>sha256:</c> and 64 hex).</param>
public sealed record PlannedCaseVariant(Guid CaseRevisionId, string VariantHash);

/// <summary>
/// How much of a suite revision a run's plan covers: the required members the revision declares and how many of them
/// the plan holds at least one execution for. Optional members and planned executions outside the revision are in
/// neither number.
/// </summary>
/// <param name="RequiredMembers">The revision's <c>suite_member</c> rows with <c>required = true</c>.</param>
/// <param name="CoveredMembers">How many of those the plan names with the same case revision and variant hash.</param>
public sealed record SuiteCoverageCounts(int RequiredMembers, int CoveredMembers);
