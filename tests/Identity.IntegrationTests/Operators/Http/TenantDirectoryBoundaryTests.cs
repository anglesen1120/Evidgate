using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.TenantDirectoryTestSupport;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// Boundaries of the directory: the 200-row cap on both sides (exactly 200 and one more), the
/// look-ahead row never handed out, and cursor edges (empty, at/exactly beyond an id, a deleted target,
/// and hand-altered or repeated values).
/// </summary>
[Trait("Category", "Docker")]
public sealed class TenantDirectoryBoundaryTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Guid Id(int number) =>
        Guid.Parse("00000000-0000-7000-8000-" + number.ToString("x12", CultureInfo.InvariantCulture));

    private static async Task SeedBulkAsync(OperatorHttpTestHost host, int count) =>
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.organization (id, name, slug)
            select ('00000000-0000-7000-8000-' || lpad(to_hex(g), 12, '0'))::uuid,
                   'qa-org-' || g, 'qa-org-' || g
              from generate_series(1, @count) g
            """,
            ("count", count));

    /// <summary>The cursor format the endpoint issues: the lowercase id and the digest's first four bytes.</summary>
    private static string CursorFor(Guid id)
    {
        var text = id.ToString("D");
        var digest = SHA256.HashData(Encoding.ASCII.GetBytes("organization-directory:" + text));
        return text + "." + Convert.ToHexStringLower(digest.AsSpan(0, 4));
    }

    [Fact]
    public async Task Directory_Limit200_ExactPageOf200_EndsWithoutCursor()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedBulkAsync(host, 200);
        var subject = "op-dir-qa-200-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        var answer = await GetOrgsAsync(client, signed, "?limit=200");

        var items = AssertDirectoryPageShape(answer);
        items.GetArrayLength().ShouldBe(200);
        answer.NextCursor.ShouldBeNull("exactly 200 rows fit one page with no continuation");
        answer.ItemIds.ShouldBe([.. Enumerable.Range(1, 200).Select(number => Id(number).ToString("D"))]);
        answer.ItemStatuses.ShouldAllBe(status => status == "active");
        var rows = await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject));
        rows.Count.ShouldBe(1);
        rows[0].PageLimit.ShouldBe(200);
        rows[0].RowCount.ShouldBe(200);
    }

    [Fact]
    public async Task Directory_Limit200_WithOneMoreRow_Returns200ThenTheLookAheadRemainder()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedBulkAsync(host, 201);
        var subject = "op-dir-qa-201-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        var first = await GetOrgsAsync(client, signed, "?limit=200");

        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        first.ItemIds.Length.ShouldBe(200, "the 201st row is only the look-ahead and is never handed out");
        first.ItemIds[0].ShouldBe(Id(1).ToString("D"));
        first.ItemIds[^1].ShouldBe(Id(200).ToString("D"));
        first.ItemIds.ShouldNotContain(Id(201).ToString("D"));
        first.NextCursor.ShouldNotBeNull("a 201st row means a continuation exists");

        var second = await GetOrgsAsync(
            client, signed, "?limit=200&cursor=" + Uri.EscapeDataString(first.NextCursor!));

        AssertDirectoryPageShape(second);
        second.ItemIds.ShouldBe([Id(201).ToString("D")]);
        second.NextCursor.ShouldBeNull();

        var rows = await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject));
        rows.Count.ShouldBe(2);
        rows.Select(row => row.PageLimit).ShouldBe([200, 200]);
        rows.Select(row => row.RowCount).Order().ShouldBe([1, 200]);
    }

    [Fact]
    public async Task Directory_CursorEdges_EmptyIsFirstPage_UnknownOrDeletedTargetsAreKeysetBounds()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        await SeedOrganizationAsync(host, Id(1), "edge-1", "edge-1", []);
        await SeedOrganizationAsync(host, Id(2), "edge-2", "edge-2", [], status: "deleted");
        await SeedOrganizationAsync(host, Id(3), "edge-3", "edge-3", []);
        var subject = "op-dir-qa-cursor-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        // An empty value means "no cursor", exactly like an absent one.
        var empty = await GetOrgsAsync(client, signed, "?limit=1&cursor=");
        AssertDirectoryPageShape(empty);
        empty.ItemIds.ShouldBe([Id(1).ToString("D")]);
        empty.NextCursor.ShouldNotBeNull();

        // The id may be one that is not a listed organization: it is an opaque keyset bound, not a lookup.
        var beyondAll = await GetOrgsAsync(
            client, signed,
            "?limit=10&cursor=" + Uri.EscapeDataString(CursorFor(Guid.Parse("ffffffff-ffff-7fff-8fff-ffffffffffff"))));
        AssertDirectoryPageShape(beyondAll);
        beyondAll.ItemIds.ShouldBeEmpty();
        beyondAll.NextCursor.ShouldBeNull();

        var beforeAll = await GetOrgsAsync(
            client, signed, "?limit=10&cursor=" + Uri.EscapeDataString(CursorFor(Id(0))));
        AssertDirectoryPageShape(beforeAll);
        beforeAll.ItemIds.ShouldBe([Id(1).ToString("D"), Id(3).ToString("D")]);

        // A cursor for the deleted row still bounds the next key range; the deleted row itself stays hidden.
        var atDeleted = await GetOrgsAsync(
            client, signed, "?limit=10&cursor=" + Uri.EscapeDataString(CursorFor(Id(2))));
        AssertDirectoryPageShape(atDeleted);
        atDeleted.ItemIds.ShouldBe([Id(3).ToString("D")]);
        atDeleted.NextCursor.ShouldBeNull();

        var atLast = await GetOrgsAsync(
            client, signed, "?limit=10&cursor=" + Uri.EscapeDataString(CursorFor(Id(3))));
        AssertDirectoryPageShape(atLast);
        atLast.ItemIds.ShouldBeEmpty();
        atLast.NextCursor.ShouldBeNull();

        // Hand-altered or repeated cursors are refused before any database call: no audit row.
        // Id(10) carries a hex letter so upper-casing the id is a real alteration.
        var good = CursorFor(Id(10));
        var upperId = good[..36].ToUpperInvariant() + good[36..];
        upperId.ShouldNotBe(good);
        var audited = (await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject))).Count;
        foreach (var bad in new[]
        {
            "?limit=10&cursor=" + Uri.EscapeDataString(upperId),
            "?limit=10&cursor=" + Uri.EscapeDataString(good + " "),
            "?limit=10&cursor=" + Uri.EscapeDataString(good) + "&cursor=" + Uri.EscapeDataString(good),
        })
        {
            var refused = await GetOrgsAsync(client, signed, bad);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, bad);
            refused.ErrorCode.ShouldBe("request_invalid", bad);
            refused.FirstErrorDetail.GetProperty("path").GetString().ShouldBe("cursor", bad);
            refused.FirstErrorDetail.GetProperty("reason").GetString().ShouldBe("malformed", bad);
        }

        (await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject))).Count.ShouldBe(
            audited, "a refused cursor opens no directory page and writes no audit row");
    }
}
