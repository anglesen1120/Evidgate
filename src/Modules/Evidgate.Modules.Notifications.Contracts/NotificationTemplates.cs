namespace Evidgate.Modules.Notifications.Contracts;

/// <summary>The closed list of mails the platform writes; the table's CHECK holds the same five (and the sign-in link outside it).</summary>
public static class NotificationTemplates
{
    /// <summary>
    /// The e-mailed sign-in link. Not in <see cref="All"/>: a sign-in link is a credential held in memory and is never
    /// stored as a notification row, so the table's CHECK does not list it.
    /// </summary>
    public const string SignInLink = "magic_link";
    public const string Invite = "invite";

    public const string SupportGrant = "support_grant";

    public const string SupportGrantRequested = "support_grant_requested";

    public const string SupportGrantExpired = "support_grant_expired";

    public const string QuotaWarning = "quota_warning";

    public static IReadOnlyList<string> All { get; } =
        [Invite, SupportGrant, SupportGrantRequested, SupportGrantExpired, QuotaWarning];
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

    public const string Scopes = "scopes";
}
