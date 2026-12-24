using Evidgate.Modules.Notifications.Contracts;

namespace Evidgate.Modules.Notifications.Templates;

/// <summary>
/// Turns the comma-separated scope codes of a support request into the words a mail prints. An unknown code is kept
/// verbatim with a warning, so a new scope is never silently hidden from the administrator asked to approve it.
/// </summary>
internal static class SupportGrantScopes
{
    internal const string ProjectRead = "project:read";

    internal const string BillingWrite = "billing:write";

    internal const string UsageRead = "usage:read";

    internal const string EnglishUsageRead = "Evidgate support can read your organization's usage totals";

    internal const string VietnameseUsageRead = "Bộ phận hỗ trợ Evidgate có thể đọc tổng mức sử dụng của tổ chức";

    internal const string EnglishProjectRead = "Evidgate support can read the named projects";

    internal const string EnglishBillingWrite = "Evidgate support can change the organization's plan";

    internal const string VietnameseProjectRead = "Bộ phận hỗ trợ Evidgate có thể đọc các dự án được nêu";

    internal const string VietnameseBillingWrite = "Bộ phận hỗ trợ Evidgate có thể thay đổi gói của tổ chức";

    /// <summary>The words of each code for one locale; an unknown code is kept as written and flagged.</summary>
    /// <param name="locale">The recipient's language, <c>vi</c> or <c>en</c>.</param>
    /// <param name="codes">Comma-separated scope codes, as stored in the notification parameters.</param>
    internal static string Describe(string locale, string codes)
    {
        ArgumentNullException.ThrowIfNull(codes);

        var words = new List<string>();
        foreach (var raw in codes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            words.Add(Word(locale, TemplateSubstitution.Clean(raw)));
        }

        if (words.Count == 0)
        {
            throw new ArgumentException("a support request mail needs at least one scope code", nameof(codes));
        }

        return string.Join("; ", words);
    }

    private static string Word(string locale, string code)
    {
        var vietnamese = string.Equals(locale, "vi", StringComparison.Ordinal);
        return code switch
        {
            ProjectRead => vietnamese ? VietnameseProjectRead : EnglishProjectRead,
            BillingWrite => vietnamese ? VietnameseBillingWrite : EnglishBillingWrite,
            UsageRead => vietnamese ? VietnameseUsageRead : EnglishUsageRead,
            _ => vietnamese
                ? $"{code} (cảnh báo: phạm vi không xác định)"
                : $"{code} (warning: unrecognized scope)",
        };
    }
}
