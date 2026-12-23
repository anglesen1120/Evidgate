using Evidgate.Modules.Catalog.Contracts;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// One planned execution of a run, reduced to what a JUnit report's identity hint can be matched against
/// (<c>classname</c>/<c>name</c> → <c>execution_key</c>).
/// </summary>
/// <param name="ExecutionKey">The planned execution's key (<c>^[0-9a-f]{64}$</c>).</param>
/// <param name="CaseName">The case's declared name, e.g. <c>test_capture_declined</c>.</param>
/// <param name="FilePath">The revision's file path, e.g. <c>tests/test_payments.py</c>.</param>
internal sealed record PlannedExecutionHint(string ExecutionKey, string CaseName, string FilePath);

/// <summary>
/// The run's planned executions behind the shared <see cref="TestNameIndex"/> classification. <b>Only a unique match
/// resolves:</b> an identity hint can name several planned executions (one per variant, or two cases with the same
/// name in different files), and picking one of them would attribute a result to another case, so it resolves to
/// <see langword="null"/> and the testcase is reported as <c>unmapped_case</c>.
/// </summary>
internal sealed class PlannedExecutionIndex
{
    /// <summary>The one read of the run's plan: key, case name and revision path, one row per planned execution.</summary>
    internal const string SelectSql = """
        select pe.execution_key as "ExecutionKey", tc.name as "CaseName", tr.file_path as "FilePath"
          from public.planned_execution pe
          join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
          join public.test_case tc on tc.org_id = tr.org_id and tc.id = tr.case_id
         where pe.org_id = @org_id
           and pe.run_id = @run_id
        """;

    /// <summary>The most characters of a report's <c>classname</c> this index inspects; a longer one is unresolved.</summary>
    public const int MaxClassnameLength = TestNameIndex.MaxClassnameLength;

    /// <summary>The most characters of a report's <c>name</c> this index inspects; a longer one is unresolved.</summary>
    public const int MaxNameLength = TestNameIndex.MaxNameLength;

    /// <summary>The most dotted segments a <c>classname</c> may carry; a deeper one is unresolved.</summary>
    public const int MaxClassnameSegments = TestNameIndex.MaxClassnameSegments;

    private readonly TestNameIndex _index;

    private PlannedExecutionIndex(TestNameIndex index) => _index = index;

    /// <summary>Builds the lookup from the rows the plan read returned.</summary>
    /// <param name="rows">One row per planned execution; an empty plan builds an empty index.</param>
    public static PlannedExecutionIndex Build(IEnumerable<PlannedExecutionHint> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        return new PlannedExecutionIndex(TestNameIndex.Build(rows.Select(row => (row.ExecutionKey, row.CaseName, row.FilePath))));
    }

    /// <summary>Resolves one testcase's identity hint to a planned execution key, or <see langword="null"/>.</summary>
    /// <param name="classname">The raw <c>classname</c> attribute; empty when the report omits it.</param>
    /// <param name="name">The raw <c>name</c> attribute; empty when the report omits it.</param>
    public string? Resolve(string classname, string name)
    {
        var matched = _index.Match(classname, name);
        return matched.Count == 1 ? matched.First() : null;
    }
}
