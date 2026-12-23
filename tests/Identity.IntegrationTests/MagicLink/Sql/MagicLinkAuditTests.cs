using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// The <c>auth.magic_link_requested</c> rows written by <c>evidgate_resolve.magic_link_issue</c> itself: one row
/// per admitting organization on an <c>issued</c> outcome, none on <c>throttled</c>, <c>ineligible</c> or
/// <c>ambiguous</c>, the org chain still verifies with the production verifier, and the metadata carries no
/// address, link, token or hash.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkAuditTests : MagicLinkSqlTestBase
{
    private const string SampleRequestId = "req-s753-magic-1";
    private const string SampleTraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    public MagicLinkAuditTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>Two admitting orgs: one row in each chain, no address in the metadata, both chains verify.</summary>
    [Fact]
    public async Task Issued_Writes_One_Row_Per_Admitting_Org_And_Chain_Verifies()
    {
        var email = NewAddress("audit-issued");
        var (user, orgA) = await SeedActiveMemberAsync(email);
        var orgB = await SeedOrgAsync();
        await SeedMembershipAsync(orgB, user);
        var token = FreshHash();

        var result = await IssueAsync(
            email, tokenHmac: token, requestId: SampleRequestId, traceId: SampleTraceId);

        result.Outcome.ShouldBe("issued");
        result.Recipient.ShouldBe(email);
        (await VerifyChainAsync(orgA)).ShouldBeNull("the issue row verifies in the first org chain");
        (await VerifyChainAsync(orgB)).ShouldBeNull("the issue row verifies in the second org chain");

        var localPart = email[..email.IndexOf('@', StringComparison.Ordinal)];
        var tokenBase64 = Convert.ToBase64String(token);
        var tokenHex = Convert.ToHexString(token);

        foreach (var org in new[] { orgA, orgB })
        {
            var entry = (await AuditRowsAsync(org)).ShouldHaveSingleItem();
            entry.Action.ShouldBe(RequestedAction);
            entry.ActorType.ShouldBe("user");
            entry.ActorId.ShouldBe(user.ToString("D"));
            entry.ObjectType.ShouldBe("user");
            entry.ObjectId.ShouldBe(user.ToString("D"));
            entry.RequestId.ShouldBe(SampleRequestId);
            entry.TraceId.ShouldBe(SampleTraceId);

            using var metadata = JsonDocument.Parse(entry.Metadata);
            metadata.RootElement.EnumerateObject().Select(property => property.Name).ToArray()
                .ShouldBe(["provider"]);
            metadata.RootElement.GetProperty("provider").GetString().ShouldBe("email");

            entry.Metadata.ShouldNotContain(email, Case.Insensitive);
            entry.Metadata.ShouldNotContain(localPart, Case.Insensitive);
            entry.Metadata.ShouldNotContain("example.test", Case.Insensitive);
            entry.Metadata.ShouldNotContain(tokenBase64, Case.Insensitive);
            entry.Metadata.ShouldNotContain(tokenHex, Case.Insensitive);
        }
    }

    /// <summary>Throttled, ineligible, ambiguous and unknown requests write no audit row at all.</summary>
    [Fact]
    public async Task No_Audit_Row_On_Throttled_Ineligible_Ambiguous_Or_Unknown()
    {
        var email = NewAddress("audit-throttle");
        var (_, throttledOrg) = await SeedActiveMemberAsync(email);
        (await IssueAsync(email, limit: 1)).Outcome.ShouldBe("issued");
        (await IssueAsync(email, limit: 1)).Outcome.ShouldBe("throttled");
        (await AuditCountAsync(throttledOrg)).ShouldBe(1, "the throttled request adds no row");

        var refusedEmail = NewAddress("audit-ineligible");
        var (_, refusedOrg) = await SeedActiveMemberAsync(refusedEmail, magicLinkEnabled: false);
        (await IssueAsync(refusedEmail)).Outcome.ShouldBe("ineligible");
        (await AuditCountAsync(refusedOrg)).ShouldBe(0);

        var sharedEmail = NewAddress("audit-ambiguous");
        var (_, sharedA) = await SeedActiveMemberAsync(sharedEmail);
        var (_, sharedB) = await SeedActiveMemberAsync(sharedEmail);
        (await IssueAsync(sharedEmail)).Outcome.ShouldBe("ambiguous");
        (await AuditCountAsync(sharedA)).ShouldBe(0);
        (await AuditCountAsync(sharedB)).ShouldBe(0);

        var unknownOrg = await SeedOrgAsync();
        (await IssueAsync(NewAddress("audit-unknown"))).Outcome.ShouldBe("ineligible");
        (await AuditCountAsync(unknownOrg)).ShouldBe(0);
    }

    private Task<long> AuditCountAsync(Guid orgId) =>
        OwnerScalarAsync<long>(
            "select count(*) from public.audit_log where org_id = @org and action = @action",
            ("org", orgId),
            ("action", RequestedAction));
}
