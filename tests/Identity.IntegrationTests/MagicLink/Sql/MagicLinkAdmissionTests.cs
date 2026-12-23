using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// The admission rule of <c>evidgate.magic_link_admitting_orgs</c> as the issue and consume definers apply it: a
/// magic link is refused when ANY non-deleted organization with an active membership of the user has the switch
/// off, lists an Entra tenant, or lists e-mail domains that do not admit the address, and needs at least one
/// active organization. Covers the suspension, deletion, ended-membership, disabled-user, shared-address and
/// unknown-address boundaries named by the plan.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkAdmissionTests : MagicLinkSqlTestBase
{
    public MagicLinkAdmissionTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>Two active orgs, one with the switch off: the whole user-wide sign-in is refused.</summary>
    [Fact]
    public async Task Two_Orgs_One_Switched_Off_Is_Refused()
    {
        var email = NewAddress("switch");
        var (user, admitted) = await SeedActiveMemberAsync(email);
        var refused = await SeedOrgAsync(magicLinkEnabled: false);
        await SeedMembershipAsync(refused, user);

        var result = await IssueAsync(email);

        result.Outcome.ShouldBe("ineligible");
        result.Recipient.ShouldBeNull();
        result.Locale.ShouldBeNull();
        (await ChallengeCountAsync(user)).ShouldBe(0);
        (await AuditCountAsync(admitted)).ShouldBe(0);
        (await AuditCountAsync(refused)).ShouldBe(0);
    }

    /// <summary>Once the refusing organization's membership ends, the remaining active org admits the address.</summary>
    [Fact]
    public async Task Refusing_Membership_Ended_Admits_Again()
    {
        var email = NewAddress("ended");
        var (user, admitted) = await SeedActiveMemberAsync(email);
        var refused = await SeedOrgAsync(magicLinkEnabled: false);
        var membership = await SeedMembershipAsync(refused, user);

        (await IssueAsync(email)).Outcome.ShouldBe("ineligible");

        await SetMembershipStatusAsync(membership, "removed");

        var result = await IssueAsync(email);
        result.Outcome.ShouldBe("issued");
        result.Recipient.ShouldBe(email);
        (await AuditCountAsync(admitted)).ShouldBe(1, "only the admitting org receives an audit row");
        (await AuditCountAsync(refused)).ShouldBe(0);
    }

    /// <summary>Deleting the refusing organization removes its refusal: the active org admits again.</summary>
    [Fact]
    public async Task Refusing_Org_Deleted_Admits_Again()
    {
        var email = NewAddress("deleted");
        var (user, admitted) = await SeedActiveMemberAsync(email);
        var refused = await SeedOrgAsync(magicLinkEnabled: false);
        await SeedMembershipAsync(refused, user);

        (await IssueAsync(email)).Outcome.ShouldBe("ineligible");

        await SetOrgStatusAsync(refused, "deleted");

        var result = await IssueAsync(email);
        result.Outcome.ShouldBe("issued");
        result.Recipient.ShouldBe(email);
        (await AuditCountAsync(admitted)).ShouldBe(1);
        (await AuditCountAsync(refused)).ShouldBe(0);
    }

    /// <summary>Switching the last org off between issue and consume makes consume answer <c>no_membership</c>.</summary>
    [Fact]
    public async Task Switch_Off_Between_Issue_And_Consume_Refuses_Consume()
    {
        var email = NewAddress("between");
        var (_, org) = await SeedActiveMemberAsync(email);
        var token = FreshHash();
        var browser = FreshHash();

        (await IssueAsync(email, tokenHmac: token, browserHmac: browser)).Outcome.ShouldBe("issued");
        await SetOrgEnabledAsync(org, enabled: false);

        var consumed = await ConsumeAsync(token, browser);
        consumed.Outcome.ShouldBe("no_membership", "consume re-checks the admission rule");
        (await ConsumeAsync(token, browser)).Outcome.ShouldBe("gone", "the challenge was consumed once");
    }

    /// <summary>A membership that ended between issue and consume also makes consume answer <c>no_membership</c>.</summary>
    [Fact]
    public async Task Membership_Ended_Between_Issue_And_Consume_Refuses_Consume()
    {
        var email = NewAddress("ended-before-consume");
        var org = await SeedOrgAsync();
        var user = await SeedUserAsync(email);
        var membership = await SeedMembershipAsync(org, user);
        var token = FreshHash();
        var browser = FreshHash();

        (await IssueAsync(email, tokenHmac: token, browserHmac: browser)).Outcome.ShouldBe("issued");
        await SetMembershipStatusAsync(membership, "removed");

        (await ConsumeAsync(token, browser)).Outcome.ShouldBe("no_membership");
    }

    /// <summary>An organization that lists an Entra tenant refuses the magic link until the list is cleared.</summary>
    [Fact]
    public async Task Entra_List_Refuses()
    {
        var email = NewAddress("entra");
        var tenant = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var (user, org) = await SeedActiveMemberAsync(email, allowedEntraTenantIds: [tenant]);

        (await IssueAsync(email)).Outcome.ShouldBe("ineligible");
        (await ChallengeCountAsync(user)).ShouldBe(0);

        await OwnerExecuteAsync(
            "update public.organization set allowed_entra_tenant_ids = null where id = @org",
            ("org", org));

        (await IssueAsync(email)).Outcome.ShouldBe("issued");
    }

    /// <summary>
    /// A domain list admits a matching address with a trailing dot and blank entries, refuses another domain,
    /// and a blank-only list restricts nothing.
    /// </summary>
    [Fact]
    public async Task Domain_List_Admits_And_Refuses_With_Trailing_Dot_And_Blank_Entries()
    {
        var admittedAddress = NewAddress("domains-admit");
        await SeedActiveMemberAsync(admittedAddress, allowedEmailDomains: [" example.test. ", "   "]);
        (await IssueAsync(admittedAddress)).Outcome.ShouldBe("issued");

        var refusedAddress = $"{Guid.NewGuid():N}@refused.test";
        await SeedActiveMemberAsync(refusedAddress, allowedEmailDomains: ["example.test"]);
        var refused = await IssueAsync(refusedAddress);
        refused.Outcome.ShouldBe("ineligible");
        refused.Recipient.ShouldBeNull();

        var blankAddress = NewAddress("domains-blank");
        await SeedActiveMemberAsync(blankAddress, allowedEmailDomains: ["   ", ""]);
        (await IssueAsync(blankAddress)).Outcome.ShouldBe("issued");
    }

    /// <summary>
    /// A suspended organization neither admits on its own nor is ignored as a refuser; a deleted one does neither.
    /// </summary>
    [Fact]
    public async Task Suspended_And_Deleted_Orgs()
    {
        var suspendedAlone = NewAddress("suspended-alone");
        await SeedActiveMemberAsync(suspendedAlone, orgStatus: "suspended");
        (await IssueAsync(suspendedAlone)).Outcome.ShouldBe("ineligible");

        var suspendedRefuser = NewAddress("suspended-refuser");
        var (refuser, _) = await SeedActiveMemberAsync(suspendedRefuser);
        var suspended = await SeedOrgAsync(magicLinkEnabled: false, status: "suspended");
        await SeedMembershipAsync(suspended, refuser);
        (await IssueAsync(suspendedRefuser)).Outcome.ShouldBe("ineligible");

        var deletedRefuser = NewAddress("deleted-refuser");
        var (deletedMember, activeForDeleted) = await SeedActiveMemberAsync(deletedRefuser);
        var deleted = await SeedOrgAsync(magicLinkEnabled: false, status: "deleted");
        await SeedMembershipAsync(deleted, deletedMember);
        var admitted = await IssueAsync(deletedRefuser);
        admitted.Outcome.ShouldBe("issued");
        (await AuditCountAsync(activeForDeleted)).ShouldBe(1);
        (await AuditCountAsync(deleted)).ShouldBe(0);

        var deletedAlone = NewAddress("deleted-alone");
        await SeedActiveMemberAsync(deletedAlone, orgStatus: "deleted");
        (await IssueAsync(deletedAlone)).Outcome.ShouldBe("ineligible");
    }

    /// <summary>A disabled account with an active membership is refused before the admission rule runs.</summary>
    [Fact]
    public async Task Disabled_User_Is_Ineligible()
    {
        var email = NewAddress("disabled");
        var (user, org) = await SeedActiveMemberAsync(email, userStatus: "disabled");

        var result = await IssueAsync(email);

        result.Outcome.ShouldBe("ineligible");
        result.Recipient.ShouldBeNull();
        (await ChallengeCountAsync(user)).ShouldBe(0);
        (await AuditCountAsync(org)).ShouldBe(0);
    }

    /// <summary>An address shared by two users is ambiguous: no link is issued and no audit row is written.</summary>
    [Fact]
    public async Task Shared_Address_Is_Ambiguous()
    {
        var email = NewAddress("shared");
        var (first, orgA) = await SeedActiveMemberAsync(email);
        var (second, orgB) = await SeedActiveMemberAsync(email);

        var result = await IssueAsync(email);

        result.Outcome.ShouldBe("ambiguous");
        result.Recipient.ShouldBeNull();
        result.Locale.ShouldBeNull();
        (await ChallengeCountAsync(first)).ShouldBe(0);
        (await ChallengeCountAsync(second)).ShouldBe(0);
        (await AuditCountAsync(orgA)).ShouldBe(0);
        (await AuditCountAsync(orgB)).ShouldBe(0);
    }

    /// <summary>Only an active membership counts; a pending or removed one and no membership at all are refused.</summary>
    [Fact]
    public async Task User_Without_Active_Membership_Is_Ineligible()
    {
        var pendingEmail = NewAddress("pending");
        var pendingOrg = await SeedOrgAsync();
        var pendingUser = await SeedUserAsync(pendingEmail);
        await SeedMembershipAsync(pendingOrg, pendingUser, "pending");
        (await IssueAsync(pendingEmail)).Outcome.ShouldBe("ineligible");

        var removedEmail = NewAddress("removed");
        await SeedActiveMemberAsync(removedEmail, membershipStatus: "removed");
        (await IssueAsync(removedEmail)).Outcome.ShouldBe("ineligible");

        var noMemberEmail = NewAddress("no-member");
        await SeedUserAsync(noMemberEmail);
        (await IssueAsync(noMemberEmail)).Outcome.ShouldBe("ineligible");

        var mixedEmail = NewAddress("mixed");
        var (mixedUser, _) = await SeedActiveMemberAsync(mixedEmail);
        var pendingSecond = await SeedOrgAsync();
        await SeedMembershipAsync(pendingSecond, mixedUser, "pending");
        (await IssueAsync(mixedEmail)).Outcome.ShouldBe("issued", "a pending membership in another org does not refuse");
    }

    /// <summary>An unknown address is ineligible with no recipient, no locale and no audit row.</summary>
    [Fact]
    public async Task Unknown_Address_Is_Ineligible_Without_Recipient_Or_Audit()
    {
        var org = await SeedOrgAsync();
        var unknown = NewAddress("nobody");

        var result = await IssueAsync(unknown);

        result.Outcome.ShouldBe("ineligible");
        result.Recipient.ShouldBeNull();
        result.Locale.ShouldBeNull();
        (await AuditCountAsync(org)).ShouldBe(0);
    }

    /// <summary>The issued outcome carries the stored recipient and preferred locale; a null locale stays null.</summary>
    [Fact]
    public async Task Issued_Carries_Recipient_And_Preferred_Locale()
    {
        var viEmail = NewAddress("locale-vi");
        var org = await SeedOrgAsync();
        var viUser = await SeedUserAsync(viEmail, preferredLocale: "vi");
        await SeedMembershipAsync(org, viUser);

        var vi = await IssueAsync(viEmail);
        vi.Outcome.ShouldBe("issued");
        vi.Recipient.ShouldBe(viEmail);
        vi.Locale.ShouldBe("vi");

        var nullEmail = NewAddress("locale-null");
        var nullUser = await SeedUserAsync(nullEmail, preferredLocale: null);
        await SeedMembershipAsync(org, nullUser);

        var noLocale = await IssueAsync(nullEmail);
        noLocale.Outcome.ShouldBe("issued");
        noLocale.Recipient.ShouldBe(nullEmail);
        noLocale.Locale.ShouldBeNull();
    }

    private Task<int> SetOrgEnabledAsync(Guid org, bool enabled) =>
        OwnerExecuteAsync(
            "update public.organization set magic_link_enabled = @enabled where id = @org",
            ("enabled", enabled),
            ("org", org));

    private Task<int> SetOrgStatusAsync(Guid org, string status) =>
        OwnerExecuteAsync(
            "update public.organization set status = @status where id = @org",
            ("status", status),
            ("org", org));

    private Task<int> SetMembershipStatusAsync(Guid membership, string status) =>
        OwnerExecuteAsync(
            "update public.membership set status = @status where id = @id",
            ("status", status),
            ("id", membership));

    private Task<long> ChallengeCountAsync(Guid userId) =>
        OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where user_id = @user",
            ("user", userId));

    private Task<long> AuditCountAsync(Guid orgId) =>
        OwnerScalarAsync<long>(
            "select count(*) from public.audit_log where org_id = @org and action = @action",
            ("org", orgId),
            ("action", RequestedAction));
}
