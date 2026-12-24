using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Templates;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The scope words of the support request mail and the truthfulness of the quota warning reword.</summary>
public sealed partial class NotificationTemplateTests
{
    [Fact]
    public void SupportGrantRequested_RendersEveryKnownScopeInWords_ViAndEn()
    {
        var en = NotificationTemplateCatalog.Render(
            NotificationTemplates.SupportGrantRequested, "en", Parameters(NotificationTemplates.SupportGrantRequested), null);
        var vi = NotificationTemplateCatalog.Render(
            NotificationTemplates.SupportGrantRequested, "vi", Parameters(NotificationTemplates.SupportGrantRequested), null);

        en.Subject.ShouldContain("Support access requested");
        en.Text.ShouldContain(SupportGrantScopes.EnglishProjectRead);
        en.Text.ShouldContain(SupportGrantScopes.EnglishBillingWrite);
        en.Text.ShouldNotContain(SupportGrantScopes.ProjectRead);
        en.Text.ShouldNotContain(SupportGrantScopes.BillingWrite);
        en.Text.ShouldContain("approve or ignore it in Evidgate");
        en.Text.ShouldContain(ExpiresShown);

        vi.Subject.ShouldContain("Yêu cầu quyền truy cập hỗ trợ");
        vi.Text.ShouldContain(SupportGrantScopes.VietnameseProjectRead);
        vi.Text.ShouldContain(SupportGrantScopes.VietnameseBillingWrite);
        vi.Text.ShouldNotContain(SupportGrantScopes.ProjectRead);
        vi.Text.ShouldNotContain(SupportGrantScopes.BillingWrite);
        vi.Text.ShouldContain("phê duyệt hoặc bỏ qua yêu cầu này trong Evidgate");
        vi.Text.ShouldContain(ExpiresShown);

        foreach (var rendered in new[] { en, vi })
        {
            rendered.Text.ShouldNotContain("http://");
            rendered.Text.ShouldNotContain("https://");
            rendered.Html.ShouldNotContain("<a ");
            rendered.ToString().ShouldBe(nameof(RenderedEmail));
        }
    }

    [Fact]
    public void SupportGrantRequested_UsageReadIsNamedInWords_ViAndEn()
    {
        var parameters = Parameters(NotificationTemplates.SupportGrantRequested);
        parameters[NotificationParameters.Scopes] = "usage:read";

        var en = NotificationTemplateCatalog.Render(
            NotificationTemplates.SupportGrantRequested, "en", parameters, null);
        var vi = NotificationTemplateCatalog.Render(
            NotificationTemplates.SupportGrantRequested, "vi", parameters, null);

        en.Text.ShouldContain(SupportGrantScopes.EnglishUsageRead);
        vi.Text.ShouldContain(SupportGrantScopes.VietnameseUsageRead);
        en.Text.ShouldNotContain("unrecognized scope");
        vi.Text.ShouldNotContain(SupportGrantScopes.UsageRead);
    }

    [Fact]
    public void SupportGrantRequested_UnknownScopeIsKeptRawWithAWarning_ViAndEn()
    {
        var parameters = Parameters(NotificationTemplates.SupportGrantRequested);
        parameters[NotificationParameters.Scopes] = "project:read,ghost:write";

        var en = NotificationTemplateCatalog.Render(
            NotificationTemplates.SupportGrantRequested, "en", parameters, null);
        var vi = NotificationTemplateCatalog.Render(
            NotificationTemplates.SupportGrantRequested, "vi", parameters, null);

        en.Text.ShouldContain("ghost:write (warning: unrecognized scope)");
        vi.Text.ShouldContain("ghost:write (cảnh báo: phạm vi không xác định)");
        en.Text.ShouldContain(SupportGrantScopes.EnglishProjectRead);
        vi.Text.ShouldContain(SupportGrantScopes.VietnameseProjectRead);
    }

    [Fact]
    public void QuotaWarning_SaysOrganizationOrOneOfItsProjects_ViAndEn()
    {
        var en = NotificationTemplateCatalog.Render(
            NotificationTemplates.QuotaWarning, "en", Parameters(NotificationTemplates.QuotaWarning), null);
        var vi = NotificationTemplateCatalog.Render(
            NotificationTemplates.QuotaWarning, "vi", Parameters(NotificationTemplates.QuotaWarning), null);

        en.Text.ShouldContain("the ingest quota of the organization or of one of its projects is 80% used");
        vi.Text.ShouldContain("hạn mức ingest của tổ chức hoặc của một trong các dự án của tổ chức đã được sử dụng 80%");
    }
}
