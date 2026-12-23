namespace Evidgate.Modules.Notifications.Application;

/// <summary>The closed list of optional mail an organisation may switch off. Invite, support-grant and sign-in mail are never optional.</summary>
internal static class NotificationPreferenceCategories
{
    /// <summary>Quota warnings. The only category a preference may name today.</summary>
    public const string QuotaWarning = "quota_warning";
}
