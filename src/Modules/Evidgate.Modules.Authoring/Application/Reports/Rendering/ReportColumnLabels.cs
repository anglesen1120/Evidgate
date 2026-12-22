namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Column headers for machine keys that a snapshot does not label. Consulted only where a builder emits no label:
/// snapshot labels always win, so a translated label is never replaced by this table.
/// </summary>
internal static class ReportColumnLabels
{
    /// <summary>The traceability status values: covered/uncovered for requirements and linked/unlinked/stale_only for cases.</summary>
    internal const string StatusSet = "status";

    /// <summary>The boolean stale-link flag shown as a word.</summary>
    internal const string StaleFlagSet = "stale_flag";

    /// <summary>The manual test case state.</summary>
    internal const string StateSet = "state";

    /// <summary>The checklist item and test case priority.</summary>
    internal const string PrioritySet = "priority";

    /// <summary>The requirement kind.</summary>
    internal const string KindSet = "kind";

    // Closed database value sets (requirement_kind_check, manual_test_case_priority_check, manual_test_case_state_check,
    // and the builder's traceability statuses). These checks are the source of truth: a new code there needs a row here.
    private static readonly Dictionary<string, Dictionary<string, (string English, string Vietnamese)>> Values = new()
    {
        [StatusSet] = new()
        {
            ["covered"] = ("Covered", "Đã có kiểm thử"),
            ["uncovered"] = ("Uncovered", "Chưa có kiểm thử"),
            ["linked"] = ("Linked", "Đã liên kết"),
            ["unlinked"] = ("Unlinked", "Chưa liên kết"),
            ["stale_only"] = ("Stale only", "Chỉ có liên kết lỗi thời"),
        },
        [StaleFlagSet] = new()
        {
            ["true"] = ("Yes", "Có"),
            ["false"] = ("No", "Không"),
        },
        [StateSet] = new()
        {
            ["draft"] = ("Draft", "Bản nháp"),
            ["approved"] = ("Approved", "Đã duyệt"),
            ["retired"] = ("Retired", "Đã ngừng"),
        },
        [PrioritySet] = new()
        {
            ["critical"] = ("Critical", "Nghiêm trọng"),
            ["high"] = ("High", "Cao"),
            ["medium"] = ("Medium", "Trung bình"),
            ["low"] = ("Low", "Thấp"),
        },
        [KindSet] = new()
        {
            ["user_story"] = ("User story", "Câu chuyện người dùng"),
            ["acceptance_criterion"] = ("Acceptance criterion", "Tiêu chí chấp nhận"),
            ["epic"] = ("Epic", "Hạng mục lớn"),
            ["spec_section"] = ("Spec section", "Mục đặc tả"),
            ["other"] = ("Other", "Khác"),
        },
    };

    private static readonly Dictionary<string, (string English, string Vietnamese)> Table = new()
    {
        ["id"] = ("ID", "Mã"),
        ["title"] = ("Title", "Tiêu đề"),
        ["kind"] = ("Kind", "Loại"),
        ["ref"] = ("Reference", "Tham chiếu"),
        ["version_no"] = ("Version", "Phiên bản"),
        ["current_version_no"] = ("Current version", "Phiên bản hiện tại"),
        ["priority"] = ("Priority", "Ưu tiên"),
        ["checklist_items"] = ("Checklist items", "Mục checklist"),
        ["cases"] = ("Cases", "Ca kiểm thử"),
        ["total_cases"] = ("Total cases", "Tổng số ca kiểm thử"),
        ["status"] = ("Status", "Trạng thái"),
        ["stale_cases"] = ("Stale cases", "Ca kiểm thử lỗi thời"),
        ["stale_requirements"] = ("Stale requirements", "Yêu cầu lỗi thời"),
        ["has_stale_link"] = ("Stale link", "Liên kết lỗi thời"),
        ["item"] = ("Item", "Hạng mục"),
        ["state"] = ("State", "Tình trạng"),
        ["description"] = ("Description", "Mô tả"),
        ["url"] = ("URL", "Đường dẫn"),
    };

    internal static IEnumerable<string> Keys => Table.Keys;

    // The language was validated as en or vi before any section is mapped.
    internal static string Header(string language, string key)
    {
        var (english, vietnamese) = Table[key];
        return language == "vi" ? vietnamese : english;
    }

    // A value outside the closed set (a newer code the table does not know yet) is shown unchanged, never blank.
    internal static string Value(string language, string set, string code)
    {
        if (!Values.TryGetValue(set, out var values) || !values.TryGetValue(code, out var labels))
        {
            return code;
        }

        return language == "vi" ? labels.Vietnamese : labels.English;
    }
}
