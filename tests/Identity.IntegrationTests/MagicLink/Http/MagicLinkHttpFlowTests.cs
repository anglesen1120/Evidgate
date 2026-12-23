using System.Net;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// Acceptance (b), (c), (d), (f) and (g): one session for the matching browser, one identical 401 for every
/// dead challenge, wrong-browser attempts leave the challenge usable until the fifth kills it, an account or
/// organization change between request and verify produces no session, and the refusal routes change nothing.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkHttpFlowTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    [Fact]
    public async Task Matching_Browser_Gets_Exactly_One_Session_And_Every_Dead_Challenge_Is_One_401()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        const string memberAddress = "member-b@example.test";
        var (userId, _) = await SeedActiveMemberAsync(memberAddress);

        var (token, cookie) = await RequestLinkAsync(client, mail, memberAddress);
        using var accepted = await VerifyAsync(client, token, cookie);
        accepted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        SessionCookieValue(accepted).ShouldNotBeNullOrWhiteSpace();
        (await SessionCountAsync(userId)).ShouldBe(1);

        using var replay = await VerifyAsync(client, token, cookie);
        AssertVerifyRefused(replay, HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(replay)).ShouldBe("token_invalid");
        var deadBody = await ComparableBodyAsync(replay);

        using var unknown = await VerifyAsync(client, new string('A', 43), cookie);
        AssertVerifyRefused(unknown, HttpStatusCode.Unauthorized);
        (await ComparableBodyAsync(unknown)).ShouldBe(deadBody);

        var (expiredToken, expiredCookie) = await RequestLinkAsync(client, mail, memberAddress);
        await OwnerExecuteAsync(
            "update public.magic_link_challenge set created_at = now() - interval '20 minutes', expires_at = now() - interval '5 minutes' where consumed_at is null",
            []);
        using var expired = await VerifyAsync(client, expiredToken, expiredCookie);
        AssertVerifyRefused(expired, HttpStatusCode.Unauthorized);
        (await ComparableBodyAsync(expired)).ShouldBe(deadBody);

        var (killedToken, killedCookie) = await RequestLinkAsync(client, mail, memberAddress);
        await OwnerExecuteAsync("update public.magic_link_challenge set failed_attempts = 5 where consumed_at is null", []);
        using var killed = await VerifyAsync(client, killedToken, killedCookie);
        AssertVerifyRefused(killed, HttpStatusCode.Unauthorized);
        (await ComparableBodyAsync(killed)).ShouldBe(deadBody);

        (await SessionCountAsync(userId)).ShouldBe(1, "no dead challenge adds a session");
    }

    [Fact]
    public async Task Two_Parallel_Verifies_Issue_One_Session()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("parallel-verify");
        var (userId, _) = await SeedActiveMemberAsync(address);

        var (token, cookie) = await RequestLinkAsync(client, mail, address);
        using var firstClient = host.CreateClient();
        using var secondClient = host.CreateClient();
        var both = await Task.WhenAll(
            VerifyAsync(firstClient, token, cookie),
            VerifyAsync(secondClient, token, cookie));
        both.Count(response => response.StatusCode == HttpStatusCode.NoContent).ShouldBe(1, "two parallel verifies issue one session");
        both.Count(response => response.StatusCode == HttpStatusCode.Unauthorized).ShouldBe(1);
        foreach (var response in both)
        {
            response.Dispose();
        }

        (await SessionCountAsync(userId)).ShouldBe(1);
    }

    [Fact]
    public async Task Another_Browser_Gets_401_And_The_Fifth_Wrong_Attempt_Kills_The_Challenge()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        const string browserAddress = "member-c@example.test";
        await SeedActiveMemberAsync(browserAddress);

        var (token, cookie) = await RequestLinkAsync(client, mail, browserAddress);
        using var wrong = await VerifyAsync(client, token, "another-browser-secret");
        AssertVerifyRefused(wrong, HttpStatusCode.Unauthorized);
        using var stillUsable = await VerifyAsync(client, token, cookie);
        stillUsable.StatusCode.ShouldBe(HttpStatusCode.NoContent, "one wrong browser must leave the challenge usable");

        var (secondToken, secondCookie) = await RequestLinkAsync(client, mail, browserAddress);
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using var wrongAgain = await VerifyAsync(client, secondToken, "another-browser-secret-" + attempt);
            AssertVerifyRefused(wrongAgain, HttpStatusCode.Unauthorized);
        }

        using var fifth = await VerifyAsync(client, secondToken, "another-browser-secret-5");
        AssertVerifyRefused(fifth, HttpStatusCode.Unauthorized);
        using var afterFive = await VerifyAsync(client, secondToken, secondCookie);
        AssertVerifyRefused(afterFive, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Disabled_Removed_Switched_Off_And_Deleted_Between_Request_And_Verify_Give_No_Session()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        const string disabledAddress = "member-d1@example.test";
        const string removedAddress = "member-d2@example.test";
        const string switchedAddress = "member-d3@example.test";
        const string deletedAddress = "member-d4@example.test";
        var (disabledUser, disabledOrg) = await SeedActiveMemberAsync(disabledAddress);
        var (removedUser, removedOrg) = await SeedActiveMemberAsync(removedAddress);
        var (switchedUser, switchedOrg) = await SeedActiveMemberAsync(switchedAddress);
        var (deletedUser, deletedOrg) = await SeedActiveMemberAsync(deletedAddress);

        var (disabledToken, disabledCookie) = await RequestLinkAsync(client, mail, disabledAddress);
        await OwnerExecuteAsync("update public.\"user\" set status = 'disabled' where id = @user", [("user", disabledUser)]);
        using var disabled = await VerifyAsync(client, disabledToken, disabledCookie);
        AssertVerifyRefused(disabled, HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(disabled)).ShouldBe("account_disabled");
        (await SessionCountAsync(disabledUser)).ShouldBe(0);

        var (removedToken, removedCookie) = await RequestLinkAsync(client, mail, removedAddress);
        await OwnerExecuteAsync("update public.membership set status = 'removed' where user_id = @user", [("user", removedUser)]);
        using var removed = await VerifyAsync(client, removedToken, removedCookie);
        AssertVerifyRefused(removed, HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(removed)).ShouldBe("no_membership");
        (await SessionCountAsync(removedUser)).ShouldBe(0);

        var (switchToken, switchCookie) = await RequestLinkAsync(client, mail, switchedAddress);
        await OwnerExecuteAsync("update public.organization set magic_link_enabled = false where id = @org", [("org", switchedOrg)]);
        using var switched = await VerifyAsync(client, switchToken, switchCookie);
        AssertVerifyRefused(switched, HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(switched)).ShouldBe("no_membership");
        (await SessionCountAsync(switchedUser)).ShouldBe(0);

        var (deletedToken, deletedCookie) = await RequestLinkAsync(client, mail, deletedAddress);
        await OwnerExecuteAsync("update public.organization set status = 'deleted' where id = @org", [("org", deletedOrg)]);
        using var deleted = await VerifyAsync(client, deletedToken, deletedCookie);
        AssertVerifyRefused(deleted, HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(deleted)).ShouldBe("no_membership");
        (await SessionCountAsync(deletedUser)).ShouldBe(0);

        disabledOrg.ShouldNotBe(Guid.Empty);
        removedOrg.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Two_Orgs_With_One_Switched_Off_Refuse_Until_The_Refuser_Is_Ended_Or_Deleted()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("two-orgs");
        var user = await SeedUserAsync(address);
        var enabledOrg = await SeedOrgAsync(magicLinkEnabled: true);
        var refusingOrg = await SeedOrgAsync(magicLinkEnabled: false);
        await SeedMembershipAsync(enabledOrg, user);
        var refusingMembership = await SeedMembershipAsync(refusingOrg, user);

        using (var refused = await RequestAsync(client, address))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        mail.Messages.ShouldBeEmpty("one switched-off active org refuses admission");

        await OwnerExecuteAsync(
            "update public.membership set status = 'removed' where id = @membership",
            [("membership", refusingMembership)]);
        var (token, cookie) = await RequestLinkAsync(client, mail, address);
        using var afterEnded = await VerifyAsync(client, token, cookie);
        afterEnded.StatusCode.ShouldBe(HttpStatusCode.NoContent, "the refusing membership ended: the enabled org admits");

        var deletedAddress = NewAddress("two-orgs-deleted");
        var deletedUser = await SeedUserAsync(deletedAddress);
        var admitting = await SeedOrgAsync(magicLinkEnabled: true);
        var toDelete = await SeedOrgAsync(magicLinkEnabled: false);
        await SeedMembershipAsync(admitting, deletedUser);
        await SeedMembershipAsync(toDelete, deletedUser);
        await OwnerExecuteAsync("update public.organization set status = 'deleted' where id = @org", [("org", toDelete)]);
        var (deletedToken, deletedCookie) = await RequestLinkAsync(client, mail, deletedAddress);
        using var afterDeleted = await VerifyAsync(client, deletedToken, deletedCookie);
        afterDeleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, "a deleted org no longer refuses");
    }

    [Fact]
    public async Task Foreign_Origin_Form_Oversize_And_Get_Change_Nothing()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = "member-filters@example.test";
        await SeedActiveMemberAsync(address);

        var beforeChallenge = await OwnerScalarAsync("select count(*) from public.magic_link_challenge");
        var beforeThrottle = await OwnerScalarAsync("select count(*) from public.magic_link_throttle");
        var beforeAudit = await OwnerScalarAsync("select count(*) from public.audit_log where action = 'auth.magic_link_requested'");

        using var foreign = await PostJsonAsync(client, RequestPath, $$"""{"email":"{{address}}"}""", origin: "https://evil.example");
        foreign.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var form = await PostJsonAsync(
            client,
            RequestPath,
            "email=" + Uri.EscapeDataString(address),
            mediaType: "application/x-www-form-urlencoded");
        form.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        using var oversize = await PostJsonAsync(
            client,
            RequestPath,
            "{\"email\":\"" + new string('a', 4096) + "@example.test\"}");
        oversize.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        using var get = await client.GetAsync(RequestPath, Token);
        get.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);

        using var getVerify = await client.GetAsync(VerifyPath, Token);
        getVerify.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);

        (await OwnerScalarAsync("select count(*) from public.magic_link_challenge")).ShouldBe(beforeChallenge);
        (await OwnerScalarAsync("select count(*) from public.magic_link_throttle")).ShouldBe(beforeThrottle);
        (await OwnerScalarAsync("select count(*) from public.audit_log where action = 'auth.magic_link_requested'")).ShouldBe(beforeAudit);
        mail.Messages.ShouldBeEmpty();

        // The verify route issues the session, so the same refusals must leave a live link untouched.
        var (token, cookie) = await RequestLinkAsync(client, mail, address);
        var body = $$"""{"token":"{{token}}"}""";
        var header = MagicCookie + "=" + cookie;
        using var foreignVerify = await PostJsonAsync(client, VerifyPath, body, header, origin: "https://evil.example");
        foreignVerify.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var formVerify = await PostJsonAsync(
            client, VerifyPath, "token=" + token, header, mediaType: "application/x-www-form-urlencoded");
        formVerify.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        using var oversizeVerify = await PostJsonAsync(
            client, VerifyPath, "{\"token\":\"" + new string('a', 4096) + "\"}", header);
        oversizeVerify.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        using var noCookie = await VerifyAsync(client, token);
        AssertVerifyRefused(noCookie, HttpStatusCode.Unauthorized);

        (await OwnerScalarAsync("select count(*) from public.magic_link_challenge where consumed_at is null")).ShouldBe(1);
        using var verified = await VerifyAsync(client, token, cookie);
        verified.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Missing_Pepper_Or_Seam_Answers_The_Same_503_Before_The_Body_Is_Read()
    {
        using var noPepperHost = MagicLinkHttpHost.Start(Fixture, withPepper: false, mail: new CapturingMagicLinkMail());
        using var noPepper = noPepperHost.CreateClient();
        using var noSeamHost = MagicLinkHttpHost.Start(Fixture, withPepper: true, mail: null);
        using var noSeam = noSeamHost.CreateClient();

        var bodies = new List<(string Name, string Body, string RetryAfter)>();
        using (var malformed = await PostJsonAsync(noPepper, RequestPath, "not-json", mediaType: "text/plain"))
        {
            malformed.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            bodies.Add(("no-pepper-malformed", await ComparableBodyAsync(malformed), malformed.Headers.GetValues("Retry-After").Single()));
        }

        using (var member = await RequestAsync(noPepper, "member-g@example.test"))
        {
            member.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            bodies.Add(("no-pepper-member", await ComparableBodyAsync(member), member.Headers.GetValues("Retry-After").Single()));
        }

        using (var unknown = await RequestAsync(noSeam, "unknown-g@example.test"))
        {
            unknown.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            bodies.Add(("no-seam-unknown", await ComparableBodyAsync(unknown), unknown.Headers.GetValues("Retry-After").Single()));
        }

        // Verify needs only the pepper: it sends nothing.
        using (var verify = await VerifyAsync(noPepper, new string('A', 43)))
        {
            verify.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            bodies.Add(("no-pepper-verify", await ComparableBodyAsync(verify), verify.Headers.GetValues("Retry-After").Single()));
        }

        bodies.Select(entry => (entry.Body, entry.RetryAfter)).Distinct().Count().ShouldBe(1, "one identical 503 and Retry-After for every address and cause");
    }
}
