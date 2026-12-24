using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Templates;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The bilingual templates: parity, value handling, the invite link and the single-pass guarantee.</summary>
public sealed partial class NotificationTemplateTests
{
    private const string InvitePath = "https://app.evidgate.test/invite?x=1&y=2#invite_token=tok-123";
    private const string Expires = "2026-12-24T10:30:00Z";
    private const string ExpiresShown = "2026-12-24 10:30 UTC";

    private static readonly Uri InviteLink = new(InvitePath, UriKind.Absolute);

    [Fact]
    public void EveryTemplate_RendersInBothLocales_WithIdenticalPlaceholderSets()
    {
        NotificationTemplates.All.ShouldBe(
            [
                NotificationTemplates.Invite,
                NotificationTemplates.SupportGrant,
                NotificationTemplates.SupportGrantRequested,
                NotificationTemplates.SupportGrantExpired,
                NotificationTemplates.QuotaWarning,
            ]);

        foreach (var template in NotificationTemplates.All)
        {
            var english = Placeholders(NotificationTemplateCatalog.CopyFor(template, "en"));
            var vietnamese = Placeholders(NotificationTemplateCatalog.CopyFor(template, "vi"));

            vietnamese.ShouldBe(english, $"{template} has the same placeholders in vi and en");
            english.ShouldBe(ExpectedPlaceholders(template), $"{template} placeholders");
        }
    }

    [Fact]
    public void Render_EveryTemplateAndLocale_FillsEveryPlaceholder()
    {
        foreach (var template in NotificationTemplates.All)
        {
            foreach (var locale in new[] { "vi", "en" })
            {
                var rendered = NotificationTemplateCatalog.Render(
                    template,
                    locale,
                    Parameters(template),
                    template == NotificationTemplates.Invite ? InviteLink : null);

                rendered.Subject.ShouldNotBeNullOrWhiteSpace();
                rendered.Subject.ShouldNotContain("\n");
                rendered.Text.ShouldContain("Acme");
                rendered.Html.ShouldContain("Acme");
                rendered.Subject.ShouldNotContain("{");
                rendered.Text.ShouldNotContain("{");
                rendered.Html.ShouldNotContain("{");
            }
        }
    }

    [Fact]
    public void Render_Invite_CarriesTheSingleUseLinkAndItsExpiryInBothLocales()
    {
        var vi = NotificationTemplateCatalog.Render(
            NotificationTemplates.Invite, "vi", Parameters(NotificationTemplates.Invite), InviteLink);
        var en = NotificationTemplateCatalog.Render(
            NotificationTemplates.Invite, "en", Parameters(NotificationTemplates.Invite), InviteLink);

        vi.Text.ShouldContain("một lần");
        vi.Text.ShouldContain("hiệu lực");
        vi.Text.ShouldContain(ExpiresShown);
        en.Text.ShouldContain("single use");
        en.Text.ShouldContain("valid until");
        en.Text.ShouldContain(ExpiresShown);

        foreach (var rendered in new[] { vi, en })
        {
            rendered.Text.ShouldContain(InvitePath);
            rendered.Html.ShouldContain(
                "href=\"https://app.evidgate.test/invite?x=1&amp;y=2#invite_token=tok-123\"");
            rendered.Text.ShouldNotContain("membership_id");
            rendered.Html.ShouldNotContain("m-1");
        }
    }

    [Fact]
    public void Render_FormatsTheExpiryAsUtc()
    {
        var parameters = Parameters(NotificationTemplates.SupportGrant);
        parameters[NotificationParameters.ExpiresAt] = "2026-12-24T17:30:00+07:00";

        var rendered = NotificationTemplateCatalog.Render(NotificationTemplates.SupportGrant, "en", parameters, null);

        rendered.Text.ShouldContain("2026-12-24 10:30 UTC");
        rendered.Html.ShouldContain("2026-12-24 10:30 UTC");
    }

    [Fact]
    public void Render_QuotaWarning_CarriesMetricUsageAndPeriod()
    {
        var rendered = NotificationTemplateCatalog.Render(
            NotificationTemplates.QuotaWarning, "en", Parameters(NotificationTemplates.QuotaWarning), null);

        rendered.Subject.ShouldContain("Acme");
        rendered.Text.ShouldContain("80%");
        rendered.Text.ShouldContain("ingest");
        rendered.Text.ShouldContain("2026-12");
        rendered.Html.ShouldContain("80%");
        rendered.Html.ShouldContain("ingest");
        rendered.Html.ShouldContain("2026-12");
    }

    [Fact]
    public void Render_HostileOrganizationName_StaysLiteralTextInSubjectTextAndHtml()
    {
        var parameters = Parameters(NotificationTemplates.Invite);
        parameters[NotificationParameters.OrganizationName] = "Evil\t<a href=x>\r\nBcc: y {link}";

        var rendered = NotificationTemplateCatalog.Render(NotificationTemplates.Invite, "en", parameters, InviteLink);

        const string cleaned = "Evil<a href=x>Bcc: y {link}";
        rendered.Subject.ShouldContain(cleaned);
        rendered.Subject.ShouldNotContain("\r");
        rendered.Subject.ShouldNotContain("\n");
        rendered.Subject.ShouldNotContain("invite_token");

        rendered.Text.ShouldContain(cleaned);
        rendered.Text.ShouldContain("{link}");
        CountOf(rendered.Text, "invite_token=").ShouldBe(1);

        rendered.Html.ShouldContain("Evil&lt;a href=x&gt;Bcc: y {link}");
        rendered.Html.ShouldNotContain("<a href=x>");
        rendered.Html.ShouldContain("{link}");
        CountOf(rendered.Html, "invite_token=").ShouldBe(2);
    }

    [Fact]
    public void Render_ValueThatLooksLikeAPlaceholder_IsNeverExpanded()
    {
        var parameters = Parameters(NotificationTemplates.Invite);
        parameters[NotificationParameters.OrganizationName] = "{link}";

        var rendered = NotificationTemplateCatalog.Render(NotificationTemplates.Invite, "en", parameters, InviteLink);

        rendered.Subject.ShouldContain("{link}");
        rendered.Subject.ShouldNotContain("invite_token");
        rendered.Text.ShouldContain("{link}");
        CountOf(rendered.Text, "invite_token=").ShouldBe(1);
        rendered.Html.ShouldContain("{link}");
        CountOf(rendered.Html, "invite_token=").ShouldBe(2);
    }

    [Theory]
    [InlineData(NotificationTemplates.Invite, NotificationParameters.OrganizationName)]
    [InlineData(NotificationTemplates.Invite, NotificationParameters.ExpiresAt)]
    [InlineData(NotificationTemplates.SupportGrant, NotificationParameters.OrganizationName)]
    [InlineData(NotificationTemplates.SupportGrant, NotificationParameters.ExpiresAt)]
    [InlineData(NotificationTemplates.SupportGrantRequested, NotificationParameters.OrganizationName)]
    [InlineData(NotificationTemplates.SupportGrantRequested, NotificationParameters.ExpiresAt)]
    [InlineData(NotificationTemplates.SupportGrantRequested, NotificationParameters.Scopes)]
    [InlineData(NotificationTemplates.SupportGrantExpired, NotificationParameters.OrganizationName)]
    [InlineData(NotificationTemplates.SupportGrantExpired, NotificationParameters.ExpiresAt)]
    [InlineData(NotificationTemplates.QuotaWarning, NotificationParameters.OrganizationName)]
    [InlineData(NotificationTemplates.QuotaWarning, NotificationParameters.Metric)]
    [InlineData(NotificationTemplates.QuotaWarning, NotificationParameters.UsedPercent)]
    [InlineData(NotificationTemplates.QuotaWarning, NotificationParameters.Period)]
    public void Render_MissingOrBlankValue_Throws(string template, string parameter)
    {
        foreach (var value in new[] { null, string.Empty, "   " })
        {
            var parameters = Parameters(template);
            if (value is null)
            {
                parameters.Remove(parameter);
            }
            else
            {
                parameters[parameter] = value;
            }

            Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.Render(
                template,
                "en",
                parameters,
                template == NotificationTemplates.Invite ? InviteLink : null));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/invite#invite_token=tok")]
    [InlineData("http://app.evidgate.test/invite#invite_token=tok")]
    [InlineData("ftp://app.evidgate.test/invite")]
    public void Render_InviteWithoutAnAbsoluteHttpsLink_Throws(string? link)
    {
        var uri = link is null ? null : new Uri(link, UriKind.RelativeOrAbsolute);

        Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.Render(
            NotificationTemplates.Invite, "en", Parameters(NotificationTemplates.Invite), uri));
    }

    [Fact]
    public void Render_UnknownTemplateOrLocale_Throws()
    {
        Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.Render(
            "unknown", "en", new Dictionary<string, string>(), null));
        Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.Render(
            NotificationTemplates.SupportGrant, "fr", Parameters(NotificationTemplates.SupportGrant), null));
        Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.CopyFor("unknown", "en"));
        Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.RequiresLink("unknown"));
    }

    [Fact]
    public void RequiresLink_IsTrueOnlyForInvite()
    {
        NotificationTemplateCatalog.RequiresLink(NotificationTemplates.Invite).ShouldBeTrue();
        NotificationTemplateCatalog.RequiresLink(NotificationTemplates.SupportGrant).ShouldBeFalse();
        NotificationTemplateCatalog.RequiresLink(NotificationTemplates.QuotaWarning).ShouldBeFalse();
    }

    [Fact]
    public void RenderedHtml_HasNoRemoteResourceOrScript()
    {
        foreach (var template in NotificationTemplates.All)
        {
            foreach (var locale in new[] { "vi", "en" })
            {
                var html = NotificationTemplateCatalog.Render(
                    template,
                    locale,
                    Parameters(template),
                    template == NotificationTemplates.Invite ? InviteLink : null).Html;

                html.ShouldNotContain("<img");
                html.ShouldNotContain("<script");
                html.ShouldNotContain("src=");
                html.ShouldNotContain("url(");
                html.ShouldNotContain("style=");
                if (template != NotificationTemplates.Invite)
                {
                    html.ShouldNotContain("http://");
                    html.ShouldNotContain("https://");
                }
            }
        }
    }

    [Fact]
    public void Substitution_UnknownPlaceholderOrMalformedPattern_Throws()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["known"] = "value" };

        Should.Throw<FormatException>(() => TemplateSubstitution.Apply("Hi {unknown}", values));
        Should.Throw<FormatException>(() => TemplateSubstitution.Apply("Hi {known", values));
        Should.Throw<FormatException>(() => TemplateSubstitution.Apply("Hi {Known}", values));
        Should.Throw<FormatException>(() => TemplateSubstitution.Apply("Hi }", values));
        Should.Throw<FormatException>(() => TemplateSubstitution.Apply("Hi {}", values));
        TemplateSubstitution.Apply("Hi {known}", values).ShouldBe("Hi value");
    }

    [Fact]
    public void RenderedEmail_ToString_PrintsNoContent()
    {
        var rendered = NotificationTemplateCatalog.Render(
            NotificationTemplates.Invite, "en", Parameters(NotificationTemplates.Invite), InviteLink);

        rendered.ToString().ShouldBe(nameof(RenderedEmail));
        rendered.ToString().ShouldNotContain("invite_token");
    }

    private static List<string> Placeholders(TemplateCopy copy) =>
        TemplateSubstitution.PlaceholdersIn(copy.Subject)
            .Concat(TemplateSubstitution.PlaceholdersIn(copy.Text))
            .Concat(TemplateSubstitution.PlaceholdersIn(copy.Html))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<string> ExpectedPlaceholders(string template) => template switch
    {
        NotificationTemplates.Invite =>
        [
            NotificationParameters.ExpiresAt,
            NotificationTemplateCatalog.LinkParameter,
            NotificationParameters.OrganizationName,
        ],
        NotificationTemplates.SupportGrant =>
        [
            NotificationParameters.ExpiresAt,
            NotificationParameters.OrganizationName,
        ],
        NotificationTemplates.SupportGrantRequested =>
        [
            NotificationParameters.ExpiresAt,
            NotificationParameters.OrganizationName,
            NotificationParameters.Scopes,
        ],
        NotificationTemplates.SupportGrantExpired =>
        [
            NotificationParameters.ExpiresAt,
            NotificationParameters.OrganizationName,
        ],
        NotificationTemplates.QuotaWarning =>
        [
            NotificationParameters.Metric,
            NotificationParameters.OrganizationName,
            NotificationParameters.Period,
            NotificationParameters.UsedPercent,
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(template)),
    };

    private static Dictionary<string, string> Parameters(string template) => template switch
    {
        NotificationTemplates.Invite => new(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "Acme",
            [NotificationParameters.ExpiresAt] = Expires,
            [NotificationParameters.MembershipId] = "m-1",
            [NotificationParameters.InviteVersion] = "3",
        },
        NotificationTemplates.SupportGrant => new(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "Acme",
            [NotificationParameters.ExpiresAt] = Expires,
        },
        NotificationTemplates.SupportGrantRequested => new(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "Acme",
            [NotificationParameters.ExpiresAt] = Expires,
            [NotificationParameters.Scopes] = "project:read,billing:write",
        },
        NotificationTemplates.SupportGrantExpired => new(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "Acme",
            [NotificationParameters.ExpiresAt] = Expires,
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
