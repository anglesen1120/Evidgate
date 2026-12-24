using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Templates;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The sign-in link template: one key outside the stored-template list, the same single placeholder in both
/// languages, the single-use/short-lived/same-browser wording, and no image, tracking, organisation name or rewrite.
/// </summary>
public sealed partial class NotificationTemplateTests
{
    private const string SignInLinkToken = "TOKEN-abc_123";
    private const string SignInLinkPath =
        "https://app.evidgate.test/sign-in/magic?next=%2Fhome&lang=en#t=" + SignInLinkToken;

    private static readonly Uri SignInLink = new(SignInLinkPath, UriKind.Absolute);

    [Fact]
    public void SignInLink_IsOutsideStoredTemplates_AndBothLocalesShareOnlyTheLinkPlaceholder()
    {
        NotificationTemplates.All.ShouldNotContain(NotificationTemplates.SignInLink);
        NotificationTemplates.All.ShouldBe(
            [
                NotificationTemplates.Invite,
                NotificationTemplates.SupportGrant,
                NotificationTemplates.SupportGrantRequested,
                NotificationTemplates.SupportGrantExpired,
                NotificationTemplates.QuotaWarning,
            ]);

        var english = Placeholders(NotificationTemplateCatalog.CopyFor(NotificationTemplates.SignInLink, "en"));
        var vietnamese = Placeholders(NotificationTemplateCatalog.CopyFor(NotificationTemplates.SignInLink, "vi"));

        vietnamese.ShouldBe(english);
        var expected = new List<string> { NotificationTemplateCatalog.LinkParameter };
        english.ShouldBe(expected);
        NotificationTemplateCatalog.RequiresLink(NotificationTemplates.SignInLink).ShouldBeTrue();
        NotificationTemplateCatalog.PrintedParameters(NotificationTemplates.SignInLink).ShouldBeEmpty();
    }

    [Fact]
    public void SignInLink_BothLocales_SaysSingleUseShortLivedSameBrowserAndIgnorable()
    {
        var vi = NotificationTemplateCatalog.Render(
            NotificationTemplates.SignInLink, "vi", new Dictionary<string, string>(), SignInLink);
        var en = NotificationTemplateCatalog.Render(
            NotificationTemplates.SignInLink, "en", new Dictionary<string, string>(), SignInLink);

        foreach (var rendered in new[] { vi, en })
        {
            rendered.Subject.ShouldNotBeNullOrWhiteSpace();
            rendered.Subject.ShouldNotContain("\n");
            rendered.Subject.ShouldNotContain("{");
            rendered.Text.ShouldNotContain("{");
            rendered.Html.ShouldNotContain("{");

            rendered.Text.ShouldContain(SignInLinkPath);
            CountOf(rendered.Text, SignInLinkToken).ShouldBe(1);
            CountOf(rendered.Html, SignInLinkToken).ShouldBe(2, "one href and one label");

            rendered.Html.ShouldContain(
                "href=\"https://app.evidgate.test/sign-in/magic?next=%2Fhome&amp;lang=en#t=" + SignInLinkToken + "\"");
            rendered.Html.ShouldNotContain("<img");
            rendered.Html.ShouldNotContain("<script");
            rendered.Html.ShouldNotContain("src=");
            rendered.Html.ShouldNotContain("url(");
            rendered.Html.ShouldNotContain("style=");
            rendered.Html.ShouldNotContain("<iframe");
        }

        vi.Text.ShouldContain("một lần");
        vi.Text.ShouldContain("ít phút");
        vi.Text.ShouldContain("trình duyệt");
        vi.Text.ShouldContain("bỏ qua");

        en.Text.ShouldContain("single use");
        en.Text.ShouldContain("shortly");
        en.Text.ShouldContain("browser");
        en.Text.ShouldContain("ignore");
    }

    [Fact]
    public void SignInLink_NeverPrintsAnOrganisationNameOrOtherParameter()
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [NotificationParameters.OrganizationName] = "AcmeOrg",
            [NotificationParameters.ExpiresAt] = Expires,
        };

        foreach (var locale in new[] { "vi", "en" })
        {
            var rendered = NotificationTemplateCatalog.Render(
                NotificationTemplates.SignInLink, locale, parameters, SignInLink);

            rendered.Subject.ShouldNotContain("AcmeOrg");
            rendered.Text.ShouldNotContain("AcmeOrg");
            rendered.Html.ShouldNotContain("AcmeOrg");
            rendered.Text.ShouldNotContain(ExpiresShown);
            rendered.Html.ShouldNotContain(ExpiresShown);
        }
    }

    [Fact]
    public void SignInLink_HostileLookingLink_StaysLiteralTextAndEscapedMarkup_Unrewritten()
    {
        const string path = "https://app.evidgate.test/sign-in/magic?next=%3Cscript%3Ealert(1)%3C%2Fscript%3E&y=1#t=" + SignInLinkToken;
        var link = new Uri(path, UriKind.Absolute);

        foreach (var locale in new[] { "vi", "en" })
        {
            var rendered = NotificationTemplateCatalog.Render(
                NotificationTemplates.SignInLink, locale, new Dictionary<string, string>(), link);

            rendered.Text.ShouldContain(path);
            CountOf(rendered.Text, path).ShouldBe(1);
            rendered.Text.ShouldNotContain("<script>");

            rendered.Html.ShouldContain("next=%3Cscript%3Ealert(1)%3C%2Fscript%3E&amp;y=1#t=" + SignInLinkToken);
            rendered.Html.ShouldNotContain("<script>");
            rendered.Html.ShouldNotContain("<script");
            rendered.Html.ShouldNotContain("<img");
        }
    }

    [Fact]
    public void SignInLink_WithoutAnAbsoluteHttpsLink_OrWithUnknownLocale_Throws()
    {
        foreach (var link in new Uri?[]
                 {
                     null,
                     new Uri("/sign-in/magic#t=" + SignInLinkToken, UriKind.RelativeOrAbsolute),
                     new Uri("http://app.evidgate.test/sign-in/magic#t=" + SignInLinkToken, UriKind.Absolute),
                 })
        {
            Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.Render(
                NotificationTemplates.SignInLink, "en", new Dictionary<string, string>(), link));
        }

        Should.Throw<ArgumentException>(() => NotificationTemplateCatalog.Render(
            NotificationTemplates.SignInLink, "fr", new Dictionary<string, string>(), SignInLink));
    }
}
