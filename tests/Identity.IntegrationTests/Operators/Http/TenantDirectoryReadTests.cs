using System.Net;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.TenantDirectoryTestSupport;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The organization directory names the id and lifecycle status only: no name, slug, domain or project
/// reaches the page, an error body or the audit row, and a deleted organization is never listed.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TenantDirectoryReadTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly Guid ActiveId = Guid.Parse("11111111-1111-7111-8111-1111111111a1");
    private static readonly Guid SuspendedId = Guid.Parse("11111111-1111-7111-8111-1111111111a2");
    private static readonly Guid DeletedId = Guid.Parse("11111111-1111-7111-8111-1111111111a3");

    [Fact]
    public async Task Directory_ListsIdAndStatusOnly_AndNeverNamesADeletedOrganization()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var logs = new CapturingLoggerProvider();
        using var host = CreateHost(dedicated, configureServices: services => services.AddSingleton<ILoggerProvider>(logs));

        var sentinel = "snt" + Guid.CreateVersion7().ToString("N");
        var activeName = $"SENTINEL NAME {sentinel}-a";
        var activeSlug = $"{sentinel}-slug-a";
        var activeDomain = $"{sentinel}-a.example.test";
        await SeedOrganizationAsync(host, ActiveId, activeName, activeSlug, [activeDomain]);
        await SeedOrganizationAsync(
            host, SuspendedId, $"SENTINEL NAME {sentinel}-b", $"{sentinel}-slug-b", [$"{sentinel}-b.example.test"],
            status: "suspended");
        await SeedOrganizationAsync(
            host, DeletedId, $"SENTINEL NAME {sentinel}-c", $"{sentinel}-slug-c", [$"{sentinel}-c.example.test"],
            status: "deleted");
        await SeedProjectAsync(host, ActiveId, $"SENTINEL PROJECT {sentinel}", $"{sentinel}-project-a");
        await SeedProjectAsync(host, DeletedId, $"SENTINEL PROJECT {sentinel}-c", $"{sentinel}-project-c");
        await SeedContactAsync(host, ActiveId, $"{sentinel}@contact.example.test");
        await SeedEvidenceAsync(host, ActiveId, $"{sentinel}-evidence.pdf");

        var subject = "op-dir-read-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var requestId = "dir-read-" + Guid.CreateVersion7().ToString("N");

        var answer = await GetOrgsAsync(client, signed, requestId: requestId);

        var items = AssertDirectoryPageShape(answer);
        items.GetArrayLength().ShouldBe(2);
        answer.ItemIds.ShouldBe([ActiveId.ToString("D"), SuspendedId.ToString("D")]);
        answer.ItemStatuses.ShouldBe(["active", "suspended"]);
        answer.NextCursor.ShouldBeNull();
        answer.ItemIds.ShouldNotContain(DeletedId.ToString("D"));
        foreach (var secret in new[] { sentinel, activeName, activeSlug, activeDomain, DeletedId.ToString("D") })
        {
            answer.Body.ShouldNotContain(secret);
        }

        var rows = await DirectoryAuditRowsAsync(dedicated, operatorId);
        rows.Count.ShouldBe(1);
        var row = rows[0];
        row.Actor.ShouldBe(operatorId);
        row.OperatorId.ShouldBe(operatorId);
        row.PageLimit.ShouldBe(50);
        row.RowCount.ShouldBe(2);
        row.RequestId.ShouldBe(requestId);
        foreach (var secret in new[]
        {
            sentinel, ActiveId.ToString("D"), SuspendedId.ToString("D"), DeletedId.ToString("D"),
        })
        {
            row.Json.ShouldNotContain(secret);
        }

        // A refused limit and a malformed cursor echo no organization either, and write no audit row.
        var badLimit = await GetOrgsAsync(client, signed, "?limit=0");
        badLimit.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badLimit.ErrorCode.ShouldBe("request_invalid");
        badLimit.FirstErrorDetail.GetProperty("path").GetString().ShouldBe("limit");
        badLimit.FirstErrorDetail.GetProperty("reason").GetString().ShouldBe("out_of_range");
        badLimit.Body.ShouldNotContain(sentinel);

        var badCursor = await GetOrgsAsync(client, signed, "?cursor=not-a-cursor");
        badCursor.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badCursor.ErrorCode.ShouldBe("request_invalid");
        badCursor.FirstErrorDetail.GetProperty("path").GetString().ShouldBe("cursor");
        badCursor.FirstErrorDetail.GetProperty("reason").GetString().ShouldBe("malformed");
        badCursor.Body.ShouldNotContain(sentinel);

        (await DirectoryAuditRowsAsync(dedicated, operatorId)).Count.ShouldBe(1);

        var logged = logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        logged.ShouldContain(text => text.Contains("/internal/operator/orgs", StringComparison.Ordinal));
        logged.ShouldNotContain(text => text.Contains(sentinel, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Directory_WritesNoAuditRow_WhenTheOperatorHasNoLiveSession()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationAsync(
            host, ActiveId, $"SENTINEL NAME {Guid.CreateVersion7():N}", "sentinel-unauth-a", ["sentinel-unauth.example.test"]);

        using var client = host.CreateOperatorClient();
        using var response = await client.GetAsync("/internal/operator/orgs", Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await DirectoryAuditCountAsync(dedicated)).ShouldBe(0L);
    }
}
