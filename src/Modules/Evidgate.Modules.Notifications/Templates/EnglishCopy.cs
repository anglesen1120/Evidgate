using Evidgate.Modules.Notifications.Contracts;

namespace Evidgate.Modules.Notifications.Templates;

/// <summary>The English words of each template. No remote resource, no script, no tracking.</summary>
internal static class EnglishCopy
{
    internal static TemplateCopy For(string template) => template switch
    {
        NotificationTemplates.Invite => Invite,
        NotificationTemplates.SignInLink => SignInLink,
        NotificationTemplates.SupportGrant => SupportGrant,
        NotificationTemplates.QuotaWarning => QuotaWarning,
        _ => throw new ArgumentException("unknown notification template", nameof(template)),
    };

    private static readonly TemplateCopy Invite = new(
        "Invitation to join {organization_name} on Evidgate",
        """
        Hello,

        You have been invited to join the organization {organization_name} on Evidgate.

        Open the link below to accept the invitation. The link is single use and valid until {expires_at}:

        {link}

        If you did not expect this invitation, you can ignore this email.
        """,
        """
        <p>Hello,</p>
        <p>You have been invited to join the organization {organization_name} on Evidgate.</p>
        <p>Open the link below to accept the invitation. The link is single use and valid until {expires_at}:</p>
        <p><a href="{link}">{link}</a></p>
        <p>If you did not expect this invitation, you can ignore this email.</p>
        """);

    private static readonly TemplateCopy SignInLink = new(
        "Your Evidgate sign-in link",
        """
        Hello,

        Open the link below to sign in to Evidgate. The link is single use, expires shortly, and works only in the browser where you asked for it:

        {link}

        If you did not ask to sign in, you can ignore this email.
        """,
        """
        <p>Hello,</p>
        <p>Open the link below to sign in to Evidgate. The link is single use, expires shortly, and works only in the browser where you asked for it:</p>
        <p><a href="{link}">{link}</a></p>
        <p>If you did not ask to sign in, you can ignore this email.</p>
        """);

    private static readonly TemplateCopy SupportGrant = new(
        "Support access for {organization_name} on Evidgate",
        """
        Hello,

        Evidgate has been granted support access to the organization {organization_name}. The access is valid until {expires_at}.

        Administrators of the organization can revoke the access sooner.
        """,
        """
        <p>Hello,</p>
        <p>Evidgate has been granted support access to the organization {organization_name}. The access is valid until {expires_at}.</p>
        <p>Administrators of the organization can revoke the access sooner.</p>
        """);

    private static readonly TemplateCopy QuotaWarning = new(
        "Quota warning for {organization_name} on Evidgate",
        """
        Hello,

        The organization {organization_name} has used {used_percent}% of its {metric} quota for the period {period}.

        Review usage in Evidgate before the limit is reached.
        """,
        """
        <p>Hello,</p>
        <p>The organization {organization_name} has used {used_percent}% of its {metric} quota for the period {period}.</p>
        <p>Review usage in Evidgate before the limit is reached.</p>
        """);
}
