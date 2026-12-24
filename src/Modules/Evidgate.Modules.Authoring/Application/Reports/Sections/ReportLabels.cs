namespace Evidgate.Modules.Authoring.Application.Reports.Sections;

/// <summary>
/// Every label a section shows, in the language the request pinned. The labels are written into the snapshot, so a
/// renderer never translates and an old report keeps its wording when this table changes.
/// </summary>
internal sealed class ReportLabels
{
    internal static readonly ReportLabels En = new()
    {
        PlanTitle = "Test plan",
        CasesTitle = "Test cases",
        TraceabilityTitle = "Traceability matrix",
        ExecutionTitle = "Execution",
        Scope = "Scope",
        Requirements = "Requirements",
        Priorities = "Priorities",
        Strategy = "Strategy",
        Environment = "Environment",
        NotProvided = "Not provided",
        Precondition = "Precondition",
        Step = "Step",
        Action = "Action",
        Data = "Data",
        Expected = "Expected result",
        OpenBugs = "Open bugs",
        BugStatusUnknown = "status unknown",
        NoFeature = "No feature",
        LinkedRequirements = "Linked requirements",
        StaleRequirements = "Requirements linked at a superseded version",
        Covered = "Covered",
        UncoveredRequirements = "Uncovered requirements",
        UnlinkedCases = "Unlinked cases",
        StaleLinks = "Stale links",
        StaleNote = "Linked to a superseded requirement version; not counted as coverage",
        PinnedVersion = "Linked version",
        CurrentVersion = "Current version",
        NoReleaseDecision = "no release decision",
        NoManualExecution = "No manual execution recorded",
        ReleaseDecision = "Release decision",
        Reasons = "Reasons",
        DecisionAbsent = "No release decision is recorded: aggregation is pending or has not produced one",
        ManualEvidenceMissing = "No manual evidence is recorded",
        ManualCaseNotPassed = "A required manual case did not pass",
        ManualCaseNotExecuted = "A required manual case was not executed",
        ManualReleaseMismatch = "Manual evidence was recorded for a different release component set",
        ManualResults = "Manual results",
        Passed = "Passed",
        Failed = "Failed",
        Blocked = "Blocked",
        Skipped = "Skipped",
        NotExecuted = "Not executed",
        FeatureNodes = "Feature nodes",
        RequirementScope = "Requirements",
        ManualRun = "Manual run",
        Release = "Release",
        AutomatedResultsTitle = "Automated results",
        Component = "Component",
        Label = "Label",
        Digest = "Digest",
        Run = "Run",
        Revision = "Evidence revision",
        Decision = "Decision",
        DecisionId = "Decision ID",
        CaseColumn = "Case",
        OutcomeColumn = "Outcome",
        RequirementColumn = "Requirement",
        TotalCases = "Total cases",
        NotLinked = "Not linked to a current requirement",
        NoRunDecision = "no run decision was used",
        ScopeNote = "Only requirements that have a test case in this release are listed. Requirements without one are not listed, so this is not full requirement coverage.",
        TimedOut = "Timed out",
        Error = "Error",
        Flaky = "Flaky",
        Unknown = "Unknown",
        NoResult = "No result",
        ComponentDigestMismatch = "A component run does not match the release digest",
        ComponentRunUnbound = "No counted run is bound to a component",
        ComponentNotEvaluated = "A component's run was not evaluated",
        ComponentFailed = "A component failed",
        ComponentInconclusive = "A component's result is inconclusive",
        MixedPolicyRevisions = "Components were judged under different policy revisions",
        AggregationBoundExceeded = "The release has more bindings than one aggregation reads",
    };

    internal static readonly ReportLabels Vi = new()
    {
        PlanTitle = "Kế hoạch kiểm thử",
        CasesTitle = "Ca kiểm thử",
        TraceabilityTitle = "Ma trận truy vết",
        ExecutionTitle = "Thực thi",
        Scope = "Phạm vi",
        Requirements = "Yêu cầu",
        Priorities = "Mức ưu tiên",
        Strategy = "Chiến lược kiểm thử",
        Environment = "Môi trường",
        NotProvided = "Chưa cung cấp",
        Precondition = "Điều kiện tiên quyết",
        Step = "Bước",
        Action = "Thao tác",
        Data = "Dữ liệu",
        Expected = "Kết quả mong đợi",
        OpenBugs = "Lỗi đang mở",
        BugStatusUnknown = "chưa rõ trạng thái",
        NoFeature = "Không thuộc tính năng nào",
        LinkedRequirements = "Yêu cầu liên kết",
        StaleRequirements = "Yêu cầu liên kết ở phiên bản đã bị thay thế",
        Covered = "Đã có kiểm thử",
        UncoveredRequirements = "Yêu cầu chưa có kiểm thử",
        UnlinkedCases = "Ca kiểm thử chưa liên kết yêu cầu",
        StaleLinks = "Liên kết lỗi thời",
        StaleNote = "Liên kết với phiên bản yêu cầu đã bị thay thế; không tính là độ phủ",
        PinnedVersion = "Phiên bản đã liên kết",
        CurrentVersion = "Phiên bản hiện tại",
        NoReleaseDecision = "không có quyết định phát hành",
        NoManualExecution = "Chưa ghi nhận lượt thực thi thủ công nào",
        ReleaseDecision = "Quyết định phát hành",
        Reasons = "Lý do",
        DecisionAbsent = "Chưa có quyết định phát hành: việc tổng hợp đang chờ hoặc chưa tạo ra quyết định",
        ManualEvidenceMissing = "Chưa ghi nhận bằng chứng thủ công",
        ManualCaseNotPassed = "Ca kiểm thử thủ công bắt buộc không đạt",
        ManualCaseNotExecuted = "Ca kiểm thử thủ công bắt buộc chưa được thực thi",
        ManualReleaseMismatch = "Bằng chứng thủ công được ghi cho tập thành phần phát hành khác",
        ManualResults = "Kết quả thủ công",
        Passed = "Đạt",
        Failed = "Không đạt",
        Blocked = "Bị chặn",
        Skipped = "Bỏ qua",
        NotExecuted = "Chưa thực thi",
        FeatureNodes = "Nút tính năng",
        RequirementScope = "Yêu cầu",
        ManualRun = "Lượt chạy thủ công",
        Release = "Bản phát hành",
        AutomatedResultsTitle = "Kết quả tự động",
        Component = "Thành phần",
        Label = "Nhãn",
        Digest = "Digest",
        Run = "Lượt chạy",
        Revision = "Phiên bản bằng chứng",
        Decision = "Quyết định",
        DecisionId = "Mã quyết định",
        CaseColumn = "Ca kiểm thử",
        OutcomeColumn = "Kết quả",
        RequirementColumn = "Yêu cầu",
        TotalCases = "Tổng số ca kiểm thử",
        NotLinked = "Không liên kết với yêu cầu hiện tại nào",
        NoRunDecision = "không có quyết định lượt chạy nào được dùng",
        ScopeNote = "Chỉ liệt kê các yêu cầu có ca kiểm thử trong bản phát hành này. Yêu cầu không có ca kiểm thử không được liệt kê, nên đây không phải là độ phủ yêu cầu đầy đủ.",
        TimedOut = "Quá thời gian",
        Error = "Lỗi",
        Flaky = "Chập chờn",
        Unknown = "Không rõ",
        NoResult = "Chưa có kết quả",
        ComponentDigestMismatch = "Lượt chạy của thành phần không khớp digest của bản phát hành",
        ComponentRunUnbound = "Không có lượt chạy nào được gắn với thành phần",
        ComponentNotEvaluated = "Lượt chạy của thành phần chưa được đánh giá",
        ComponentFailed = "Thành phần không đạt",
        ComponentInconclusive = "Kết quả của thành phần chưa kết luận",
        MixedPolicyRevisions = "Các thành phần được đánh giá theo các phiên bản chính sách khác nhau",
        AggregationBoundExceeded = "Bản phát hành có nhiều liên kết hơn số một lần tổng hợp đọc được",
    };

    internal required string PlanTitle { get; init; }
    internal required string CasesTitle { get; init; }
    internal required string TraceabilityTitle { get; init; }
    internal required string ExecutionTitle { get; init; }
    internal required string Scope { get; init; }
    internal required string Requirements { get; init; }
    internal required string Priorities { get; init; }
    internal required string Strategy { get; init; }
    internal required string Environment { get; init; }
    internal required string NotProvided { get; init; }
    internal required string Precondition { get; init; }
    internal required string Step { get; init; }
    internal required string Action { get; init; }
    internal required string Data { get; init; }
    internal required string Expected { get; init; }
    internal required string OpenBugs { get; init; }
    internal required string BugStatusUnknown { get; init; }
    internal required string NoFeature { get; init; }
    internal required string LinkedRequirements { get; init; }
    internal required string StaleRequirements { get; init; }
    internal required string Covered { get; init; }
    internal required string UncoveredRequirements { get; init; }
    internal required string UnlinkedCases { get; init; }
    internal required string StaleLinks { get; init; }
    internal required string StaleNote { get; init; }
    internal required string PinnedVersion { get; init; }
    internal required string CurrentVersion { get; init; }
    internal required string NoReleaseDecision { get; init; }
    internal required string NoManualExecution { get; init; }
    internal required string ReleaseDecision { get; init; }
    internal required string Reasons { get; init; }
    internal required string DecisionAbsent { get; init; }
    internal required string ManualEvidenceMissing { get; init; }
    internal required string ManualCaseNotPassed { get; init; }
    internal required string ManualCaseNotExecuted { get; init; }
    internal required string ManualReleaseMismatch { get; init; }
    internal required string ManualResults { get; init; }
    internal required string Passed { get; init; }
    internal required string Failed { get; init; }
    internal required string Blocked { get; init; }
    internal required string Skipped { get; init; }
    internal required string NotExecuted { get; init; }
    internal required string FeatureNodes { get; init; }
    internal required string RequirementScope { get; init; }
    internal required string ManualRun { get; init; }
    internal required string Release { get; init; }
    internal required string AutomatedResultsTitle { get; init; }
    internal required string Component { get; init; }
    internal required string Label { get; init; }
    internal required string Digest { get; init; }
    internal required string Run { get; init; }
    internal required string Revision { get; init; }
    internal required string Decision { get; init; }
    internal required string DecisionId { get; init; }
    internal required string CaseColumn { get; init; }
    internal required string OutcomeColumn { get; init; }
    internal required string RequirementColumn { get; init; }
    internal required string TotalCases { get; init; }
    internal required string NotLinked { get; init; }
    internal required string NoRunDecision { get; init; }
    internal required string ScopeNote { get; init; }
    internal required string TimedOut { get; init; }
    internal required string Error { get; init; }
    internal required string Flaky { get; init; }
    internal required string Unknown { get; init; }
    internal required string NoResult { get; init; }
    internal required string ComponentDigestMismatch { get; init; }
    internal required string ComponentRunUnbound { get; init; }
    internal required string ComponentNotEvaluated { get; init; }
    internal required string ComponentFailed { get; init; }
    internal required string ComponentInconclusive { get; init; }
    internal required string MixedPolicyRevisions { get; init; }
    internal required string AggregationBoundExceeded { get; init; }

    /// <summary>The labels of <paramref name="language"/> (<c>vi</c> or <c>en</c>); the request validation already refused any other.</summary>
    /// <param name="language">The request language.</param>
    internal static ReportLabels For(string language) => language switch
    {
        "vi" => Vi,
        "en" => En,
        _ => throw new ReportBuildException(ReportBuildException.Failed, "the report language has no labels"),
    };

    /// <summary>The display name of a scope kind.</summary>
    /// <param name="kind">One of <see cref="ReportScopeKinds"/>.</param>
    internal string ScopeKind(string kind) => kind switch
    {
        ReportScopeKinds.FeatureNodes => FeatureNodes,
        ReportScopeKinds.Requirements => RequirementScope,
        ReportScopeKinds.ManualRun => ManualRun,
        ReportScopeKinds.Release => Release,
        _ => kind,
    };

    /// <summary>The display text of a recorded release-decision reason code, or null for any code this table does not know.</summary>
    /// <param name="reason">A manual, component or release-level reason code.</param>
    internal string? Reason(string reason) => reason switch
    {
        "manual_evidence_missing" => ManualEvidenceMissing,
        "manual_case_not_passed" => ManualCaseNotPassed,
        "manual_case_not_executed" => ManualCaseNotExecuted,
        "manual_release_mismatch" => ManualReleaseMismatch,
        "component_digest_mismatch" => ComponentDigestMismatch,
        "component_run_unbound" => ComponentRunUnbound,
        "component_not_evaluated" => ComponentNotEvaluated,
        "component_failed" => ComponentFailed,
        "component_inconclusive" => ComponentInconclusive,
        "mixed_policy_revisions" => MixedPolicyRevisions,
        "aggregation_bound_exceeded" => AggregationBoundExceeded,
        _ => null,
    };

    /// <summary>A reason as shown in a snapshot: its words with the code in parentheses, or the bare code when unknown.</summary>
    /// <param name="reason">A reason code.</param>
    internal string ReasonText(string reason) => Reason(reason) is { } text ? $"{text} ({reason})" : reason;

    /// <summary>The display name of an automated case outcome; a code outside the closed set is shown unchanged.</summary>
    /// <param name="outcome">One of <see cref="ReportOutcomes"/> or a newer code.</param>
    internal string Outcome(string outcome) => outcome switch
    {
        ReportOutcomes.Passed => Passed,
        ReportOutcomes.Failed => Failed,
        ReportOutcomes.TimedOut => TimedOut,
        ReportOutcomes.Error => Error,
        ReportOutcomes.Blocked => Blocked,
        ReportOutcomes.Skipped => Skipped,
        ReportOutcomes.Flaky => Flaky,
        ReportOutcomes.Unknown => Unknown,
        ReportOutcomes.NoResult => NoResult,
        _ => outcome,
    };

    /// <summary>The display name of a manual result status, or null for a status the contract does not name.</summary>
    /// <param name="status">A manual result status or <c>not_executed</c>.</param>
    internal string? Status(string status) => status switch
    {
        ManualStatuses.Passed => Passed,
        ManualStatuses.Failed => Failed,
        ManualStatuses.Blocked => Blocked,
        ManualStatuses.Skipped => Skipped,
        ManualStatuses.NotExecuted => NotExecuted,
        _ => null,
    };
}

/// <summary>The manual result statuses a report counts; a case with no result is in its own bucket, never in one of these.</summary>
internal static class ManualStatuses
{
    internal const string Passed = "passed";
    internal const string Failed = "failed";
    internal const string Blocked = "blocked";
    internal const string Skipped = "skipped";
    internal const string NotExecuted = "not_executed";

    /// <summary>The order the counts are shown in.</summary>
    internal static readonly string[] Ordered = [Passed, Failed, Blocked, Skipped, NotExecuted];
}
