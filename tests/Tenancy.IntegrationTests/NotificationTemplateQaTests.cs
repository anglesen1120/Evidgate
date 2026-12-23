using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Templates;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Boundaries of the bilingual templates: a hostile organisation name stays literal text in the
/// plain-text part and is escaped in the HTML part for every template and both locales, without re-expanding a
/// placeholder that the value itself contains.
/// </summary>
public sealed class NotificationTemplateQaTests
{
    private const string Hostile = "Công ty <b>x</b> & \"y\" {link}";

    private static readonly Uri InviteLink = new(
        "https://app.evidgate.test/invite#invite_token=evgi_AbCdEf123456_secret",
        UriKind.Absolute);

    [Theory]
    [InlineData(NotificationTemplates.Invite)]
    [InlineData(NotificationTemplates.SupportGrant)]
    [InlineData(NotificationTemplates.QuotaWarning)]
    public void Render_HostileOrganizationName_AllTemplatesAndLocales_StaysLiteralTextAndEscapedHtml(string template)
    {
        foreach (var locale in new[] { "vi", "en" })
        {
            var parameters = Parameters(template);
            parameters[NotificationParameters.OrganizationName] = Hostile;

            var rendered = NotificationTemplateCatalog.Render(
                template,
                locale,
                parameters,
                template == NotificationTemplates.Invite ? InviteLink : null);

            rendered.Subject.ShouldContain(Hostile, Case.Sensitive, $"{template}/{locale} subject is text");
            rendered.Subject.ShouldNotContain("\n");
            rendered.Subject.ShouldNotContain("\r");
            rendered.Text.ShouldContain(Hostile, Case.Sensitive, $"{template}/{locale} text is literal");
            rendered.Text.ShouldNotContain("\r");

            rendered.Html.ShouldContain("&lt;b&gt;x&lt;/b&gt;", Case.Sensitive, $"{template}/{locale} html escapes markup");
            rendered.Html.ShouldContain("&amp;");
            rendered.Html.ShouldNotContain("<b>x</b>", Case.Sensitive, $"{template}/{locale} html has no live markup");
            rendered.Html.ShouldContain("{link}", Case.Sensitive, $"{template}/{locale} value placeholder stays literal");
            rendered.Html.ShouldContain("Công ty", Case.Sensitive, $"{template}/{locale} Vietnamese text stays readable");

            if (template == NotificationTemplates.Invite)
            {
                CountOf(rendered.Text, "invite_token=").ShouldBe(1, $"{template}/{locale} text has one link");
                CountOf(rendered.Html, "invite_token=").ShouldBe(2, $"{template}/{locale} html has one href and one label");
            }
            else
            {
                rendered.Text.ShouldNotContain("invite_token=");
                rendered.Html.ShouldNotContain("invite_token=");
            }
        }
    }

    [Fact]
    public void Render_VietnameseInvite_HostileOrganizationName_KeepsVietnameseCopy()
    {
        var parameters = Parameters(NotificationTemplates.Invite);
        parameters[NotificationParameters.OrganizationName] = Hostile;

        var rendered = NotificationTemplateCatalog.Render(
            NotificationTemplates.Invite,
            "vi",
            parameters,
            InviteLink);

        rendered.Subject.ShouldContain("Lời mời tham gia");
        rendered.Text.ShouldContain("Xin chào");
        rendered.Text.ShouldContain(Hostile);
        rendered.Html.ShouldContain("&lt;b&gt;x&lt;/b&gt;");
        rendered.Html.ShouldNotContain("<b>x</b>");
    }

    private static Dictionary<string, string> Parameters(string template) => template switch
    {
        NotificationTemplates.Invite => new(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "Acme",
            [NotificationParameters.ExpiresAt] = "2026-12-24T10:30:00Z",
            [NotificationParameters.MembershipId] = "m-1",
            [NotificationParameters.InviteVersion] = "3",
        },
        NotificationTemplates.SupportGrant => new(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "Acme",
            [NotificationParameters.ExpiresAt] = "2026-12-24T10:30:00Z",
        },
        NotificationTemplates.QuotaWarning => new(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "Acme",
            [NotificationParameters.Metric] = "ingest",
            [NotificationParameters.UsedPercent] = "80",
            [NotificationParameters.Period] = "2026-12",
        },
        _ => throw new ArgumentOutOfRangeException(nameof(template)),
    };

    private static int CountOf(string value, string fragment)
    {
        var count = 0;
        var position = 0;
        while ((position = value.IndexOf(fragment, position, StringComparison.Ordinal)) >= 0)
        {
            count++;
            position += fragment.Length;
        }

        return count;
    }
}
