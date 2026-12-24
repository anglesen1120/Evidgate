using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.TenantDirectoryTestSupport;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The directory's audit row and the page it records commit together: when the audit insert fails, the
/// caller gets an error and no organization is handed out, and the page works again once the failure is gone.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TenantDirectoryAuditFailureTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Directory_AuditInsertFailure_ReturnsAnErrorWithoutItems()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        var orgId = Guid.Parse("33333333-3333-7333-8333-3333333333a1");
        var sentinel = "auditfail" + Guid.CreateVersion7().ToString("N");
        await SeedOrganizationAsync(host, orgId, $"SENTINEL NAME {sentinel}", $"{sentinel}-slug", [$"{sentinel}.example.test"]);
        var subject = "op-dir-audit-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);

        await host.ExecuteSuperuserSqlAsync(
            """
            create function public.directory_fail_audit() returns trigger language plpgsql set search_path = '' as $$
            begin
              raise exception 'injected directory audit failure' using errcode = '23514';
            end
            $$;
            create trigger directory_fail_audit before insert on public.platform_operator_audit
              for each row when (new.action = 'organization_directory.read')
              execute function public.directory_fail_audit();
            """);

        var failed = await GetOrgsAsync(client, signed);

        ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500, failed.Body);
        failed.Root.TryGetProperty("error", out _).ShouldBeTrue(failed.Body);
        failed.Root.TryGetProperty("items", out _).ShouldBeFalse("a failed audit write hands out no item");
        failed.Body.ShouldNotContain(sentinel);
        failed.Body.ShouldNotContain(orgId.ToString("D"));
        (await DirectoryAuditCountAsync(dedicated)).ShouldBe(0L);

        await host.ExecuteSuperuserSqlAsync(
            """
            drop trigger directory_fail_audit on public.platform_operator_audit;
            drop function public.directory_fail_audit();
            """);

        var recovered = await GetOrgsAsync(client, signed);
        AssertDirectoryPageShape(recovered).GetArrayLength().ShouldBe(1);
        recovered.ItemIds.ShouldBe([orgId.ToString("D")]);
        var rows = await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject));
        rows.Count.ShouldBe(1);
        rows[0].RowCount.ShouldBe(1);
    }
}
