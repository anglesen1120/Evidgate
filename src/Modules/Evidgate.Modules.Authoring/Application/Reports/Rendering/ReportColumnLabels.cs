namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Column headers for machine keys that a snapshot does not label. Consulted only where a builder emits no label:
/// snapshot labels always win, so a translated label is never replaced by this table.
/// </summary>
internal static class ReportColumnLabels
{
    private static readonly Dictionary<string, (string English, string Vietnamese)> Table = new()
    {
        ["id"] = ("ID", "Mã"),
        ["title"] = ("Title", "Tiêu đề"),
        ["kind"] = ("Kind", "Loại"),
        ["ref"] = ("Reference", "Tham chiếu"),
        ["version_no"] = ("Version", "Phiên bản"),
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
    };

    internal static IEnumerable<string> Keys => Table.Keys;

    // The language was validated as en or vi before any section is mapped.
    internal static string Header(string language, string key)
    {
        var (english, vietnamese) = Table[key];
        return language == "vi" ? vietnamese : english;
    }
}
