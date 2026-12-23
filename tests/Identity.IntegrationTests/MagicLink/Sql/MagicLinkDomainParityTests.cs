using Evidgate.Modules.Identity.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// The SQL domain rule of <c>evidgate.magic_link_admitting_orgs</c> and the application's bind-path rule
/// <see cref="EmailDomainAllowlist.Admits"/> must agree over the same table of admin-written lists and addresses:
/// blank entries and a null/empty list restrict nothing, one trailing DNS root dot is ignored on both sides, a
/// bare dot still restricts and matches nothing, and a wildcard entry matches only itself. The SQL side is
/// exercised through the real issue definer as the app role.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkDomainParityTests : MagicLinkSqlTestBase
{
    public MagicLinkDomainParityTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>One row of the parity table: the stored list, the address and the expected admission.</summary>
    private sealed record DomainCase(string Name, string[]? Allowed, string Email, bool Admitted);

    /// <summary>Every case agrees with <see cref="EmailDomainAllowlist.Admits"/> and with the issue outcome.</summary>
    [Fact]
    public async Task Sql_Domain_Rule_Agrees_With_EmailDomainAllowlist_Admits()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var cases = new[]
        {
            new DomainCase("list-null", null, $"a-{suffix}@example.test", true),
            new DomainCase("list-empty", [], $"b-{suffix}@example.test", true),
            new DomainCase("blank-only", ["   "], $"c-{suffix}@example.test", true),
            new DomainCase("blank-beside-domain", ["   ", "example.test"], $"d-{suffix}@example.test", true),
            new DomainCase("exact-match", ["example.test"], $"e-{suffix}@example.test", true),
            new DomainCase("entry-uppercase", ["EXAMPLE.TEST"], $"f-{suffix}@example.test", true),
            new DomainCase("entry-spaces", [" example.test "], $"g-{suffix}@example.test", true),
            new DomainCase("entry-trailing-dot", ["example.test."], $"h-{suffix}@example.test", true),
            new DomainCase("entry-two-dots", ["example.test.."], $"i-{suffix}@example.test", false),
            new DomainCase("address-trailing-dot", ["example.test"], $"j-{suffix}@example.test.", true),
            new DomainCase(
                "address-two-dots", ["example.test"], $"k-{suffix}@example.test..", false),
            new DomainCase("other-domain", ["example.test"], $"l-{suffix}@refused.test", false),
            new DomainCase("subdomain-not-admitted", ["example.test"], $"m-{suffix}@sub.example.test", false),
            new DomainCase("subdomain-named", ["sub.example.test"], $"n-{suffix}@sub.example.test", true),
            new DomainCase("dot-only-entry", ["."], $"o-{suffix}@example.test", false),
            new DomainCase(
                "dot-only-beside-domain", [".", "example.test"], $"p-{suffix}@example.test", true),
            new DomainCase(
                "wildcard-not-pattern", ["*.example.test"], $"q-{suffix}@sub.example.test", false),
            new DomainCase(
                "wildcard-literal", ["*.example.test"], $"r-{suffix}@*.example.test", true),
            new DomainCase(
                "punycode", ["xn--bcher-kva.example"], $"s-{suffix}@xn--bcher-kva.example", true),
        };

        foreach (var item in cases)
        {
            EmailDomainAllowlist.Admits(item.Allowed, item.Email).ShouldBe(
                item.Admitted, $"{item.Name}: the C# rule must match the table's expectation");

            var (_, org) = await SeedActiveMemberAsync(item.Email, allowedEmailDomains: item.Allowed);
            var result = await IssueAsync(item.Email);

            result.Outcome.ShouldBe(
                item.Admitted ? "issued" : "ineligible",
                $"{item.Name}: SQL outcome for '{item.Email}' with [{string.Join(", ", item.Allowed ?? [])}]");
            result.Recipient.ShouldBe(item.Admitted ? item.Email : null, item.Name);
            (await OwnerScalarAsync<long>(
                "select count(*) from public.audit_log where org_id = @org and action = @action",
                ("org", org),
                ("action", RequestedAction)))
                .ShouldBe(item.Admitted ? 1L : 0L, $"{item.Name}: audit follows the outcome");
        }
    }
}
