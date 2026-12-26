using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Identity.SignUp;
using Evidgate.Testing;
using Identity.IntegrationTests.Login;
using Identity.IntegrationTests.Login.Completion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.SignUp;

/// <summary>The released list a case controls; the shipped file is empty, which keeps sign-up shut.</summary>
internal sealed class ScriptedDocuments : IReleasedDocuments
{
    internal static readonly string TermsHash = new('a', 64);

    internal static readonly string PrivacyHash = new('b', 64);

    public IReadOnlyList<ReleasedDocument> Documents { get; set; } =
    [
        new("terms", "1.0", "vi", TermsHash),
        new("privacy", "1.0", "vi", PrivacyHash),
    ];
}

/// <summary>
/// The real Api host over a private copy of the database: the switch and the plan are one per platform, so no two
/// cases may share them.
/// </summary>
internal sealed class SignUpTestWorld : IAsyncDisposable
{
    internal const string Route = "/v1/auth/sign-up";

    private SignUpTestWorld(DatabaseFixture database, ScriptedDocuments documents, FakeLoginProvider provider)
    {
        Database = database;
        Documents = documents;
        Provider = provider;
        Host = LoginCompletionTestHost.Start(
            database,
            new LoginHostSettings
            {
                Providers = [provider],
                Seams = services => services.Replace(ServiceDescriptor.Singleton<IReleasedDocuments>(documents)),
            });
        Client = Host.CreateLoginClient();
    }

    internal DatabaseFixture Database { get; }

    internal ScriptedDocuments Documents { get; }

    internal FakeLoginProvider Provider { get; }

    internal LoginCompletionTestHost Host { get; }

    internal HttpClient Client { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<SignUpTestWorld> CreateAsync(DatabaseFixture fixture)
    {
        var database = await fixture.CreateDedicatedAsync(Token);
        var world = new SignUpTestWorld(database, new ScriptedDocuments(), LoginCompletionTestHost.GoogleProvider());
        world.Person("person-1", "person-1@example.test");

        return world;
    }

    /// <summary>Who the provider says is signing in from now on.</summary>
    internal void Person(string subject, string email, bool verified = true) =>
        Provider.Result = LoginCompletionTestHost
            .IdentityProvider(LoginCompletionTestHost.Google, subject, email, verified)
            .Result;

    internal async Task SetSwitchAsync(bool open, int maxTotal = 100, int maxPerDay = 100) =>
        await ExecuteAsync(
            """
            insert into public.platform_operator (issuer, subject)
            values ('https://idp.example.test', 'sign-up-operator') on conflict do nothing;
            insert into public.sign_up_switch (scope, is_open, max_total, max_per_day, reason, set_by)
            select 'platform', @open, @total, @day, 'test', id
              from public.platform_operator where subject = 'sign-up-operator' limit 1
            on conflict (scope) do update
              set is_open = excluded.is_open, max_total = excluded.max_total, max_per_day = excluded.max_per_day
            """,
            ("open", open), ("total", maxTotal), ("day", maxPerDay));

    internal Task SeedFreePlanAsync() =>
        ExecuteAsync(
            """
            insert into public.usage_plan_revision
                (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values (pg_catalog.uuidv7(), 'free', 1, 'Free', 1000, 1000, pg_catalog.uuidv7())
            """);

    /// <summary>A world whose door is open with room for everybody and whose free plan is published.</summary>
    internal static async Task<SignUpTestWorld> CreateReadyAsync(
        DatabaseFixture fixture, int maxTotal = 100, int maxPerDay = 100)
    {
        var world = await CreateAsync(fixture);
        await world.SetSwitchAsync(open: true, maxTotal, maxPerDay);
        await world.SeedFreePlanAsync();

        return world;
    }

    /// <summary>No switch row at all: the shut default, as a fresh platform has it.</summary>
    internal Task DeleteSwitchAsync() => ExecuteAsync("delete from public.sign_up_switch");

    /// <summary>
    /// Makes every admission so far look <paramref name="age"/> old. The table is append-only even for its owner,
    /// so the guard is lifted for this one statement of a private database.
    /// </summary>
    internal Task AgeAdmissionsAsync(TimeSpan age) =>
        ExecuteAsync(
            """
            alter table public.self_signup disable trigger self_signup_append_only;
            update public.self_signup set created_at = now() - @age;
            alter table public.self_signup enable trigger self_signup_append_only
            """,
            ("age", age));

    /// <summary>The acceptance a start request carries for the terms; every member may be overridden.</summary>
    internal static object Terms(string version = "1.0", string? sha256 = null, string language = "vi") =>
        new { version, sha256 = sha256 ?? ScriptedDocuments.TermsHash, language };

    /// <summary>The acceptance a start request carries for the privacy notice.</summary>
    internal static object Privacy(string version = "1.0", string? sha256 = null, string language = "vi") =>
        new { version, sha256 = sha256 ?? ScriptedDocuments.PrivacyHash, language };

    internal static string BodyOf(object terms, object privacy) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["terms"] = terms, ["privacy"] = privacy });

    internal static string Body(string version = "1.0", bool privacy = true, string? returnUrl = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["terms"] = new { version, sha256 = ScriptedDocuments.TermsHash, language = "vi" },
            ["return_url"] = returnUrl,
        };
        if (privacy)
        {
            body["privacy"] = new { version = "1.0", sha256 = ScriptedDocuments.PrivacyHash, language = "vi" };
        }

        return JsonSerializer.Serialize(body);
    }

    internal async Task<HttpResponseMessage> StartAsync(string? body = null, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = new StringContent(body ?? Body(), Encoding.UTF8, "application/json"),
        };
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await Client.SendAsync(request, Token);
    }

    /// <summary>A started sign-up: the pending cookie and its state, ready for the callback.</summary>
    internal async Task<(string Cookie, string State)> BeginAsync(string? body = null)
    {
        using var start = await StartAsync(body);
        start.StatusCode.ShouldBe(HttpStatusCode.OK, await start.Content.ReadAsStringAsync(Token));
        var (payload, cookie) = Host.PendingLogin(start);

        return (cookie, payload.State);
    }

    internal async Task<HttpResponseMessage> CallbackAsync((string Cookie, string State) pending)
    {
        using var request = LoginCompletionTestHost.CallbackRequest(
            LoginCompletionTestHost.Google, pending.Cookie, pending.State);

        return await Client.SendAsync(request, Token);
    }

    internal async Task<HttpResponseMessage> SignUpAsync() => await CallbackAsync(await BeginAsync());

    internal Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] values) =>
        LoginCompletionTestHost.OwnerScalarAsync<T>(Database, sql, values);

    /// <summary>Every table a sign-up or sign-in may write, as one comparable string.</summary>
    internal Task<string> RowsAsync() =>
        ScalarAsync<string>(
            """
            select concat_ws(',',
              (select count(*) from public.organization), (select count(*) from public."user"),
              (select count(*) from public.user_identity), (select count(*) from public.project),
              (select count(*) from public.membership), (select count(*) from public.membership_role),
              (select count(*) from public.self_signup), (select count(*) from public.legal_acceptance),
              (select count(*) from public.usage_plan_assignment), (select count(*) from public.session),
              (select count(*) from public.ai_credit_account), (select count(*) from public.ai_credit_entry),
              (select count(*) from public.audit_log))
            """);

    internal static async Task ShouldRefuseAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(status, body);
        body.ShouldContain("\"code\":\"" + code + "\"");
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        await Database.DisposeAsync();
    }

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] values) =>
        await LoginCompletionTestHost.OwnerScalarAsync<object>(Database, sql, values);
}
