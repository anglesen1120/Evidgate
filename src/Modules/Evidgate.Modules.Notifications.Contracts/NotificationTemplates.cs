namespace Evidgate.Modules.Notifications.Contracts;

/// <summary>The closed list of mails the platform writes; the table's CHECK holds the same three.</summary>
public static class NotificationTemplates
{
    public const string Invite = "invite";

    public const string SupportGrant = "support_grant";

    public const string QuotaWarning = "quota_warning";

    public static IReadOnlyList<string> All { get; } = [Invite, SupportGrant, QuotaWarning];
}

/// <summary>Keys of <see cref="NotificationRequest.Parameters"/>; the database refuses any other key.</summary>
public static class NotificationParameters
{
    public const string OrganizationName = "organization_name";

    public const string MembershipId = "membership_id";

    public const string InviteVersion = "invite_version";

    public const string ExpiresAt = "expires_at";

    public const string Metric = "metric";

    public const string UsedPercent = "used_percent";

    public const string Period = "period";
}
