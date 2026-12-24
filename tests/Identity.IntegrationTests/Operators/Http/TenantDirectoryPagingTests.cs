using System.Globalization;
using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.TenantDirectoryTestSupport;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The directory's keyset pages: size bounds, the last partial page, an empty directory, stable id order with
/// every organization once, and a cursor that is refused when malformed or edited by hand.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TenantDirectoryPagingTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Guid Id(int number) =>
        Guid.Parse("00000000-0000-7000-8000-" + number.ToString("x12", CultureInfo.InvariantCulture));

    private static async Task SeedOrganizationsAsync(OperatorHttpTestHost host, params (int Number, string Status)[] orgs)
    {
        foreach (var (number, status) in orgs)
        {
            await SeedOrganizationAsync(host, Id(number), $"org-{number}", $"org-{number}", [], status);
        }
    }

    [Fact]
    public async Task Directory_EmptyOrAllDeleted_ReturnsNoItemsAndAuditsZeroRows()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationsAsync(host, (1, "deleted"));
        var subject = "op-dir-empty-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        var answer = await GetOrgsAsync(client, signed, requestId: "dir-empty-" + Guid.CreateVersion7().ToString("N"));

        AssertDirectoryPageShape(answer).GetArrayLength().ShouldBe(0);
        answer.NextCursor.ShouldBeNull();
        var rows = await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject));
        rows.Count.ShouldBe(1);
        rows[0].PageLimit.ShouldBe(50);
        rows[0].RowCount.ShouldBe(0);
    }

    [Fact]
    public async Task Directory_FullPagesAndLastPartialPage_WalkEachIdOnceInOrder()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationsAsync(host, (1, "active"), (2, "active"), (3, "suspended"), (4, "active"), (5, "active"));
        var subject = "op-dir-pages-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);
        var seen = new List<string>();
        var pageSizes = new List<int>();
        var requestIds = new List<string>();
        string? cursor = null;

        for (var page = 0; page < 3; page++)
        {
            var requestId = $"dir-page-{page}-" + Guid.CreateVersion7().ToString("N");
            var query = "?limit=2" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
            var answer = await GetOrgsAsync(client, signed, query, requestId);
            AssertDirectoryPageShape(answer);
            seen.AddRange(answer.ItemIds);
            pageSizes.Add(answer.ItemIds.Length);
            requestIds.Add(requestId);
            cursor = answer.NextCursor;
            (page < 2).ShouldBe(cursor is not null, $"page {page} cursor presence");
        }

        (cursor is null).ShouldBeTrue("the last page carries no cursor");
        seen.ShouldBe([Id(1).ToString("D"), Id(2).ToString("D"), Id(3).ToString("D"), Id(4).ToString("D"), Id(5).ToString("D")]);
        pageSizes.ShouldBe([2, 2, 1]);
        seen.Distinct(StringComparer.Ordinal).Count().ShouldBe(5);

        var rows = await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject));
        rows.Count.ShouldBe(3);
        rows.Select(row => row.PageLimit).ShouldBe([2, 2, 2]);
        rows.Select(row => row.RowCount).Order().ShouldBe([1, 2, 2]);
        rows.Select(row => row.RequestId).Order(StringComparer.Ordinal).ShouldBe(requestIds.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Directory_ExactPageSize_EndsWithoutATrailingCursorAndSkipsDeleted()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationsAsync(host, (1, "active"), (2, "active"), (3, "deleted"), (4, "active"), (5, "active"));
        var subject = "op-dir-exact-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        var first = await GetOrgsAsync(client, signed, "?limit=2");
        AssertDirectoryPageShape(first);
        first.ItemIds.ShouldBe([Id(1).ToString("D"), Id(2).ToString("D")]);
        first.NextCursor.ShouldNotBeNull();

        var second = await GetOrgsAsync(client, signed, "?limit=2&cursor=" + Uri.EscapeDataString(first.NextCursor!));
        AssertDirectoryPageShape(second);
        second.ItemIds.ShouldBe([Id(4).ToString("D"), Id(5).ToString("D")]);
        second.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task Directory_DeletedOrganizationsInsideAndAtTheEdgeOfAPage_NeverShortenAPage()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationsAsync(
            host, (1, "deleted"), (2, "active"), (3, "deleted"), (4, "suspended"), (5, "deleted"), (6, "active"),
            (7, "deleted"));
        var subject = "op-dir-gaps-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        var first = await GetOrgsAsync(client, signed, "?limit=2");
        AssertDirectoryPageShape(first);
        first.ItemIds.ShouldBe([Id(2).ToString("D"), Id(4).ToString("D")]);
        first.NextCursor.ShouldNotBeNull();

        var second = await GetOrgsAsync(client, signed, "?limit=2&cursor=" + Uri.EscapeDataString(first.NextCursor!));
        AssertDirectoryPageShape(second);
        second.ItemIds.ShouldBe([Id(6).ToString("D")]);
        second.NextCursor.ShouldBeNull();

        // A page that the listed organizations fill exactly carries no cursor, although deleted rows follow it.
        var exact = await GetOrgsAsync(client, signed, "?limit=3");
        exact.ItemIds.ShouldBe([Id(2).ToString("D"), Id(4).ToString("D"), Id(6).ToString("D")]);
        exact.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task Directory_PageSizeOne_WalksEveryActiveOrganization()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationsAsync(host, (1, "active"), (2, "deleted"), (3, "active"), (4, "suspended"));
        var subject = "op-dir-one-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);
        var seen = new List<string>();
        string? cursor = null;

        do
        {
            var query = "?limit=1" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
            var answer = await GetOrgsAsync(client, signed, query);
            AssertDirectoryPageShape(answer);
            answer.ItemIds.Length.ShouldBe(1);
            seen.AddRange(answer.ItemIds);
            cursor = answer.NextCursor;
        }
        while (cursor is not null);

        seen.ShouldBe([Id(1).ToString("D"), Id(3).ToString("D"), Id(4).ToString("D")]);
        (await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject)))
            .Select(row => row.RowCount).ShouldBe([1, 1, 1]);
    }

    [Fact]
    public async Task Directory_LimitOutOfRangeOrNonInteger_IsRefusedWithoutAudit()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationsAsync(host, (1, "active"));
        var subject = "op-dir-limit-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        foreach (var raw in new[] { "0", "201", "-1", "abc", "1.5", "99999999999999999999" })
        {
            var refused = await GetOrgsAsync(client, signed, "?limit=" + Uri.EscapeDataString(raw));
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, raw);
            refused.ErrorCode.ShouldBe("request_invalid", raw);
            refused.FirstErrorDetail.GetProperty("path").GetString().ShouldBe("limit", raw);
            refused.FirstErrorDetail.GetProperty("reason").GetString().ShouldBe("out_of_range", raw);
            refused.Root.TryGetProperty("items", out _).ShouldBeFalse(raw);
        }

        (await DirectoryAuditCountAsync(dedicated)).ShouldBe(0L, "a refused limit opens no directory page");

        var capped = await GetOrgsAsync(client, signed, "?limit=200");
        AssertDirectoryPageShape(capped).GetArrayLength().ShouldBe(1);
        capped.NextCursor.ShouldBeNull();
        var smallest = await GetOrgsAsync(client, signed, "?limit=1");
        AssertDirectoryPageShape(smallest).GetArrayLength().ShouldBe(1);
        (await DirectoryAuditCountAsync(dedicated)).ShouldBe(2L);
    }

    [Fact]
    public async Task Directory_MalformedOrHandAlteredCursor_IsRefusedWithoutAudit()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationsAsync(host, (1, "active"), (2, "active"), (3, "active"));
        var subject = "op-dir-cursor-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        var first = await GetOrgsAsync(client, signed, "?limit=1");
        var cursor = first.NextCursor;
        cursor.ShouldNotBeNull();
        var id = cursor![..36];
        var alteredDigest = cursor[..^1] + (cursor[^1] == '0' ? '1' : '0');
        var alteredId = cursor[..35] + (cursor[35] == 'f' ? 'e' : 'f') + cursor[36..];
        var upper = cursor[37..].ToUpperInvariant();
        if (upper == cursor[37..])
        {
            upper = "AB" + cursor[39..];
        }

        foreach (var bad in new[]
        {
            "not-a-cursor",
            id,
            id + ".1234567",
            id + ".123456789",
            id + ".zzzzzzzz",
            id + "." + upper,
            alteredDigest,
            alteredId,
        })
        {
            var refused = await GetOrgsAsync(client, signed, "?limit=1&cursor=" + Uri.EscapeDataString(bad));
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, bad);
            refused.ErrorCode.ShouldBe("request_invalid", bad);
            refused.FirstErrorDetail.GetProperty("path").GetString().ShouldBe("cursor", bad);
            refused.FirstErrorDetail.GetProperty("reason").GetString().ShouldBe("malformed", bad);
            refused.Root.TryGetProperty("items", out _).ShouldBeFalse(bad);
        }

        (await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject))).Count.ShouldBe(1);

        var next = await GetOrgsAsync(client, signed, "?limit=1&cursor=" + Uri.EscapeDataString(cursor));
        AssertDirectoryPageShape(next);
        next.ItemIds.ShouldBe([Id(2).ToString("D")]);
    }
}
