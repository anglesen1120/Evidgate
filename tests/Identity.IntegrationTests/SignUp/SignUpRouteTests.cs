using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.SignUp;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Completion;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.SignUp.SignUpTestWorld;

namespace Identity.IntegrationTests.SignUp;

/// <summary>
/// Self-service sign-up on PostgreSQL through the real routes: what an accepted one writes, that every refusal
/// writes nothing, and that the ceiling holds when several people arrive at once.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SignUpRouteTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SignUp_MakesOneOwnedWorkspaceWithItsPlanAcceptanceAndAudit_AndAReplayAddsNothing()
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        var pending = await world.BeginAsync(Body(returnUrl: "/projects"));

        using (var done = await world.CallbackAsync(pending))
        {
            done.StatusCode.ShouldBe(HttpStatusCode.Found, await done.Content.ReadAsStringAsync(Token));
            done.Headers.Location!.OriginalString.ShouldBe("/projects");
            LoginCompletionTestHost.SessionCookies(done).ShouldNotBeEmpty();
        }

        var org = await world.ScalarAsync<Guid>("select org_id from public.self_signup");
        var user = await world.ScalarAsync<Guid>("select user_id from public.self_signup");
        (await world.ScalarAsync<string>(
            "select o.slug || '|' || p.slug from public.organization o join public.project p on p.org_id = o.id "
            + "where o.id = @org",
            ("org", org))).ShouldMatch(@"\Aw-[0-9a-f]{20}\|first-project\z");
        (await world.ScalarAsync<string>(
            "select string_agg(r.code, ',' order by r.code) from public.membership m "
            + "join public.membership_role mr on mr.membership_id = m.id join public.role r on r.id = mr.role_id "
            + "where m.org_id = @org and m.user_id = @user",
            ("org", org), ("user", user))).ShouldBe("release_approver,tenant_admin");
        (await world.ScalarAsync<string>(
            "select source from public.usage_plan_assignment where org_id = @org", ("org", org))).ShouldBe("sign_up");
        (await world.ScalarAsync<string>(
            "select string_agg(concat_ws('|', document, version, sha256, language), ';' order by document) "
            + "from public.legal_acceptance where org_id = @org and user_id = @user",
            ("org", org), ("user", user)))
            .ShouldBe(
                $"privacy|1.0|{ScriptedDocuments.PrivacyHash}|vi;terms|1.0|{ScriptedDocuments.TermsHash}|vi");
        var actions = await world.ScalarAsync<string>(
            "select string_agg(action, ',') from public.audit_log where org_id = @org", ("org", org));
        actions.ShouldContain("organization.sign_up");
        actions.ShouldContain("project.create");
        (await world.ScalarAsync<long>(
            "select count(*) from public.audit_log a join public.usage_plan_assignment p on p.id::text = a.object_id "
            + "where a.org_id = @org and a.action = 'plan.assign' and a.actor_type = 'user' "
            + "and a.metadata ->> 'plan_revision_id' = p.plan_revision_id::text",
            ("org", org))).ShouldBe(1);
        actions.ShouldContain("auth.login");

        var rows = await world.RowsAsync();
        using var replay = await world.CallbackAsync(pending);
        await ShouldRefuseAsync(replay, HttpStatusCode.Unauthorized, "token_invalid");
        (await world.RowsAsync()).ShouldBe(rows);
    }

    // The project is saved after the account and the organization, so this also proves those roll back.
    [Fact]
    public async Task Callback_WhenAWorkspaceSaveFails_AnswersUnavailableAndWritesNothing()
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        var pending = await world.BeginAsync();
        await world.ScalarAsync<object>(
            "create function public.sign_up_fault() returns trigger language plpgsql as "
            + "'begin raise exception ''injected fault''; end'; "
            + "create trigger sign_up_fault before insert on public.project "
            + "for each row execute function public.sign_up_fault()");
        var rows = await world.RowsAsync();

        using var response = await world.CallbackAsync(pending);

        await ShouldRefuseAsync(response, HttpStatusCode.ServiceUnavailable, "unavailable");
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Fact]
    public async Task SignUp_Again_SignsInWithoutASecondWorkspace_AndAnotherPersonGetsTheirOwn()
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        using (var first = await world.SignUpAsync())
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        using (var again = await world.SignUpAsync())
        {
            again.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        (await world.ScalarAsync<long>("select count(*) from public.self_signup")).ShouldBe(1);
        (await world.ScalarAsync<long>("select count(*) from public.organization")).ShouldBe(1);

        world.Person("person-2", "person-2@example.test");
        using (var other = await world.SignUpAsync())
        {
            other.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        (await world.ScalarAsync<long>("select count(distinct org_id) from public.self_signup")).ShouldBe(2);
        (await world.ScalarAsync<long>(
            "select count(*) from public.self_signup s join public.membership m "
            + "on m.user_id = s.user_id and m.org_id <> s.org_id")).ShouldBe(0);
    }

    [Fact]
    public async Task Start_WithNoSwitchRowOrAShutOneOrABadAcceptanceOrAForeignOrigin_SetsNoCookie()
    {
        await using var world = await SignUpTestWorld.CreateAsync(fixture);

        using (var missing = await world.StartAsync())
        {
            await ShouldRefuseAsync(missing, HttpStatusCode.Forbidden, "sign_up_closed");
            LoginCompletionTestHost.StateCookies(missing).ShouldBeEmpty();
        }

        await world.SetSwitchAsync(open: false);
        using (var shut = await world.StartAsync())
        {
            LoginCompletionTestHost.StateCookies(shut).ShouldBeEmpty();
            await ShouldRefuseAsync(shut, HttpStatusCode.Forbidden, "sign_up_closed");
        }

        await world.SetSwitchAsync(open: true);
        using (var half = await world.StartAsync(Body(privacy: false)))
        {
            await ShouldRefuseAsync(half, HttpStatusCode.UnprocessableEntity, "acceptance_required");
            LoginCompletionTestHost.StateCookies(half).ShouldBeEmpty();
        }

        using (var old = await world.StartAsync(Body(version: "0.9")))
        {
            await ShouldRefuseAsync(old, HttpStatusCode.UnprocessableEntity, "acceptance_outdated");
            LoginCompletionTestHost.StateCookies(old).ShouldBeEmpty();
        }

        using (var foreign = await world.StartAsync(origin: "https://attacker.example"))
        {
            await ShouldRefuseAsync(foreign, HttpStatusCode.Forbidden, "forbidden");
            LoginCompletionTestHost.StateCookies(foreign).ShouldBeEmpty();
        }

        world.Documents.Documents = [];
        using var unreleased = await world.StartAsync();
        await ShouldRefuseAsync(unreleased, HttpStatusCode.Forbidden, "sign_up_closed");
        LoginCompletionTestHost.StateCookies(unreleased).ShouldBeEmpty();
    }

    [Fact]
    public async Task Callback_WhenTheDoorClosedOrTheDocumentsMovedOrNoPlanExists_WritesNothing()
    {
        await using var world = await SignUpTestWorld.CreateAsync(fixture);
        await world.SetSwitchAsync(open: true);

        // No plan is published yet.
        var rows = await world.RowsAsync();
        using (var noPlan = await world.SignUpAsync())
        {
            await ShouldRefuseAsync(noPlan, HttpStatusCode.Forbidden, "sign_up_closed");
        }

        (await world.RowsAsync()).ShouldBe(rows);
        await world.SeedFreePlanAsync();

        var shut = await world.BeginAsync();
        await world.SetSwitchAsync(open: false);
        using (var closed = await world.CallbackAsync(shut))
        {
            await ShouldRefuseAsync(closed, HttpStatusCode.Forbidden, "sign_up_closed");
        }

        await world.SetSwitchAsync(open: true);
        var moved = await world.BeginAsync();
        world.Documents.Documents =
        [
            new("terms", "2.0", "vi", ScriptedDocuments.TermsHash),
            new("privacy", "1.0", "vi", ScriptedDocuments.PrivacyHash),
        ];
        using (var outdated = await world.CallbackAsync(moved))
        {
            await ShouldRefuseAsync(outdated, HttpStatusCode.UnprocessableEntity, "acceptance_outdated");
        }

        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Theory]
    [InlineData("person@example.test", false)]
    [InlineData("not-an-address", true)]
    public async Task Callback_ForAnAddressTheProviderDoesNotVouchFor_WritesNothing(string email, bool verified)
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        world.Person("person-1", email, verified);
        var rows = await world.RowsAsync();

        using var response = await world.SignUpAsync();

        await ShouldRefuseAsync(response, HttpStatusCode.Forbidden, "sign_up_email_unverified");
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Theory]
    [InlineData(1, 100)]
    [InlineData(100, 1)]
    public async Task Callback_PastACeiling_IsFullAndWritesNothing(int maxTotal, int maxPerDay)
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        await world.SetSwitchAsync(open: true, maxTotal, maxPerDay);
        using (var first = await world.SignUpAsync())
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        world.Person("person-2", "person-2@example.test");
        var rows = await world.RowsAsync();
        using var second = await world.SignUpAsync();

        await ShouldRefuseAsync(second, HttpStatusCode.Conflict, "sign_up_full");
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Fact]
    public async Task Callback_ForADisabledAccount_IsRefusedAndMakesNoWorkspace()
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        using (var signIn = await world.Host.SignInAsync(world.Client))
        {
            await ShouldRefuseAsync(signIn, HttpStatusCode.Forbidden, "no_membership");
        }

        // A plain sign-in never provisions.
        (await world.ScalarAsync<long>("select count(*) from public.self_signup")).ShouldBe(0);
        await world.ScalarAsync<object>("update public.\"user\" set status = 'disabled'");
        var rows = await world.RowsAsync();

        using var response = await world.SignUpAsync();

        await ShouldRefuseAsync(response, HttpStatusCode.Forbidden, "account_disabled");
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.UnprocessableEntity, "acceptance_required")]
    [InlineData(false, HttpStatusCode.Unauthorized, "token_invalid")]
    public async Task Callback_WithACraftedSignUpCookieThatAcceptsNothing_WritesNothing(
        bool emptyAcceptance, HttpStatusCode status, string code)
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        using var start = await world.StartAsync();
        var (payload, _) = world.Host.PendingLogin(start);
        var protector = world.Host.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(LoginStateCookie.ProtectorPurpose);
        var crafted = protector.Protect(JsonSerializer.Serialize(
            payload with { Acceptance = emptyAcceptance ? new SignUpAcceptance(null, null) : null },
            LoginStateJsonContext.Default.LoginStatePayload));
        var rows = await world.RowsAsync();

        using var response = await world.CallbackAsync((crafted, payload.State));

        await ShouldRefuseAsync(response, status, code);
        (await world.RowsAsync()).ShouldBe(rows);
    }

    [Fact]
    public async Task Ceiling_IsCountedUnderThePlatformLock_SoPeopleArrivingTogetherCannotPassIt()
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        await world.SetSwitchAsync(open: true, maxTotal: 1);
        var arrivals = 0;
        world.Provider.OnComplete = _ =>
        {
            var n = Interlocked.Increment(ref arrivals);

            return Task.FromResult(LoginCompletionTestHost.IdentityProvider(
                LoginCompletionTestHost.Google, "crowd-" + n, $"crowd-{n}@example.test").Result);
        };
        var pending = new List<(string, string)>();
        for (var i = 0; i < 3; i++)
        {
            pending.Add(await world.BeginAsync());
        }

        await using var holder = new NpgsqlConnection(world.Database.OwnerConnectionString);
        await holder.OpenAsync(Token);
        await using var transaction = await holder.BeginTransactionAsync(Token);
        await using (var take = new NpgsqlCommand(
            "select pg_catalog.pg_advisory_xact_lock(7427, pg_catalog.hashtext('platform'))", holder, transaction))
        {
            await take.ExecuteNonQueryAsync(Token);
        }

        var callbacks = pending.Select(world.CallbackAsync).ToArray();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await world.ScalarAsync<long>(
                   "select count(*) from pg_locks where locktype = 'advisory' and not granted and classid = 7427 "
                   + "and database = (select oid from pg_database where datname = current_database())") < 3)
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "all three must be waiting on the platform lock");
            await Task.Delay(25, Token);
        }

        await transaction.CommitAsync(Token);
        var statuses = new List<HttpStatusCode>();
        foreach (var response in await Task.WhenAll(callbacks))
        {
            using (response)
            {
                statuses.Add(response.StatusCode);
            }
        }

        statuses.Order().ShouldBe([HttpStatusCode.Found, HttpStatusCode.Conflict, HttpStatusCode.Conflict]);
        (await world.ScalarAsync<long>("select count(*) from public.self_signup")).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_TwiceAtOnceForOneNewAccount_MakesOneWorkspaceAndSignsBothIn()
    {
        await using var world = await SignUpTestWorld.CreateReadyAsync(fixture);
        var first = await world.BeginAsync();
        var second = await world.BeginAsync();

        var responses = await Task.WhenAll(world.CallbackAsync(first), world.CallbackAsync(second));
        foreach (var response in responses)
        {
            using (response)
            {
                response.StatusCode.ShouldBe(HttpStatusCode.Found, await response.Content.ReadAsStringAsync(Token));
            }
        }

        (await world.ScalarAsync<long>("select count(*) from public.self_signup")).ShouldBe(1);
        (await world.ScalarAsync<long>("select count(*) from public.organization")).ShouldBe(1);
    }
}
