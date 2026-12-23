using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// <c>GET</c> and <c>PUT /v1/orgs/{o}/notification-preferences</c> over the real host: default read with
/// version 0, save under <c>If-Match</c>, stale 412, unknown category 422, an audited write and another
/// organization's route id 403.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationPreferenceTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task Preferences_DefaultSaveStaleUnknownCategoryAndForeignOrg()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var api = TenancyApiFactory.RealResolver(fixture.AppConnectionString(database));
        using var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var otherUser = Guid.CreateVersion7();
        var org = await RegistryApi.CreateOrgAsync(client, user, Unique.Slug("prefs"));
        var otherOrg = await RegistryApi.CreateOrgAsync(client, otherUser, Unique.Slug("prefs-other"));
        Action<HttpRequestHeaders> caller = TenancyApiFactory.Resolved(user: user, orgHeader: org);
        var url = $"/v1/orgs/{org:D}/notification-preferences";

        var initial = await client.SendAsync(HttpMethod.Get, url, caller);
        initial.Status.ShouldBe(HttpStatusCode.OK);
        initial.Body.GetProperty("category").GetString().ShouldBe("quota_warning");
        initial.Body.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        initial.Body.GetProperty("version").GetInt32().ShouldBe(0);
        initial.ETag.ShouldBe("\"0\"");

        var saved = await client.SendAsync(
            HttpMethod.Put,
            url,
            caller,
            body: new { category = "quota_warning", enabled = false },
            ifMatch: "\"0\"");
        saved.Status.ShouldBe(HttpStatusCode.OK, saved.Body.ToString());
        saved.Body.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        saved.Body.GetProperty("version").GetInt32().ShouldBe(1);
        saved.ETag.ShouldBe("\"1\"");

        var auditCount = await fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org:D}' and action = 'notification.preference.update'");
        auditCount.ShouldBe(1);

        var stale = await client.SendAsync(
            HttpMethod.Put,
            url,
            caller,
            body: new { category = "quota_warning", enabled = true },
            ifMatch: "\"0\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.ErrorCode.ShouldBe("precondition_failed");

        var reread = await client.SendAsync(HttpMethod.Get, url, caller);
        reread.Status.ShouldBe(HttpStatusCode.OK);
        reread.Body.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        reread.Body.GetProperty("version").GetInt32().ShouldBe(1);
        reread.ETag.ShouldBe("\"1\"");

        var unknownCategory = await client.SendAsync(
            HttpMethod.Put,
            url,
            caller,
            body: new { category = "invite", enabled = false },
            ifMatch: "\"1\"");
        unknownCategory.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknownCategory.ErrorCode.ShouldBe("request_invalid");

        var restored = await client.SendAsync(
            HttpMethod.Put,
            url,
            caller,
            body: new { category = "quota_warning", enabled = true },
            ifMatch: "\"1\"");
        restored.Status.ShouldBe(HttpStatusCode.OK, restored.Body.ToString());
        restored.Body.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        restored.Body.GetProperty("version").GetInt32().ShouldBe(2);
        restored.ETag.ShouldBe("\"2\"");
        (await fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org:D}' and action = 'notification.preference.update'"))
            .ShouldBe(2);

        using var loneSurrogate = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = new StringContent("""{"category":"\ud800","enabled":false}""", Encoding.UTF8, "application/json"),
        };
        caller(loneSurrogate.Headers);
        loneSurrogate.Headers.IfMatch.Add(new EntityTagHeaderValue("\"2\""));
        using var unreadable = await client.SendAsync(loneSurrogate, TestContext.Current.CancellationToken);
        unreadable.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var foreignRead = await client.SendAsync(
            HttpMethod.Get,
            $"/v1/orgs/{otherOrg:D}/notification-preferences",
            caller);
        foreignRead.Status.ShouldBe(HttpStatusCode.Forbidden);
        var foreignWrite = await client.SendAsync(
            HttpMethod.Put,
            $"/v1/orgs/{otherOrg:D}/notification-preferences",
            caller,
            body: new { category = "quota_warning", enabled = false },
            ifMatch: "\"0\"");
        foreignWrite.Status.ShouldBe(HttpStatusCode.Forbidden);

        var otherRows = await fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.notification_preference where org_id = '{otherOrg:D}'");
        otherRows.ShouldBe(0, "a foreign organization's id reads and writes nothing");
    }
}
