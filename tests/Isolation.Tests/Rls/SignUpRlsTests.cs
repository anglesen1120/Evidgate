using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>
/// What each role may write to the sign-up tables. Cross-tenant reads of the two tenant tables are probed by the
/// generic <see cref="RlsIsolationTests"/> cases; what they cannot name is that the sign-up record has no writer but
/// its definer, that an acceptance is only ever added to the caller's own organization, and that neither is edited.
/// </summary>
[Collection(HarnessSuite.Name)]
[Trait("Category", "Docker")]
public sealed class SignUpRlsTests(DatabaseFixture fixture) : HarnessTest(fixture)
{
    private const string Denied = "42501";
    private const string AppendOnly = "23514";

    private const string Accept =
        "insert into public.legal_acceptance (id, org_id, user_id, document, version, sha256, language) "
        + "values (pg_catalog.uuidv7(), @org, @user, @document, '2026-01', pg_catalog.repeat('a', 64), 'vi')";

    private const string Record =
        "insert into public.self_signup (id, org_id, user_id) values (pg_catalog.uuidv7(), @org, @user)";

    private static readonly Guid OrgA = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly Guid OrgB = Guid.Parse("22222222-2222-7222-8222-222222222222");
    private static readonly Guid User = Guid.Parse("33333333-3333-7333-8333-333333333333");

    [Fact]
    public async Task LegalAcceptance_IsAddedOnlyToTheCallersOrganizationAndNeverChanged()
    {
        await SeedAsync();
        var app = Fixture.AppConnectionString;

        await using (var scope = await TenantScope.BeginAsync(app, OrgA))
        {
            (await scope.ExecuteAsync(Accept, ("org", OrgA), ("user", User), ("document", "privacy"))).ShouldBe(1);
        }

        (await RefusalAsync(app, OrgA, Accept, ("org", OrgB), ("user", User), ("document", "privacy"))).ShouldBe(Denied);
        (await RefusalAsync(app, null, Accept, ("org", OrgA), ("user", User), ("document", "privacy"))).ShouldBe(Denied);
        (await RefusalAsync(app, OrgA, "update public.legal_acceptance set language = 'en'")).ShouldBe(Denied);
        (await RefusalAsync(app, OrgA, "delete from public.legal_acceptance")).ShouldBe(Denied);
        (await RefusalAsync(Fixture.OwnerConnectionString, null, "update public.legal_acceptance set language = 'en'"))
            .ShouldBe(AppendOnly);
    }

    [Fact]
    public async Task SelfSignUp_HasNoWriterButItsDefinerAndTheSwitchIsUnreadable()
    {
        await SeedAsync();
        var app = Fixture.AppConnectionString;

        (await RefusalAsync(app, OrgB, Record, ("org", OrgB), ("user", Guid.CreateVersion7()))).ShouldBe(Denied);
        (await RefusalAsync(app, OrgA, "update public.self_signup set user_id = user_id")).ShouldBe(Denied);
        (await RefusalAsync(app, OrgA, "delete from public.self_signup")).ShouldBe(Denied);
        (await RefusalAsync(app, OrgA, "select 1 from public.sign_up_switch")).ShouldBe(Denied);
        (await RefusalAsync(Fixture.OwnerConnectionString, null, "update public.self_signup set user_id = user_id"))
            .ShouldBe(AppendOnly);
    }

    private static async Task<string> RefusalAsync(
        string connectionString, Guid? org, string sql, params (string Name, object Value)[] parameters)
    {
        await using var scope = await TenantScope.BeginAsync(connectionString, org);
        PostgresException refusal = await scope.CaptureErrorAsync(sql, parameters);
        return refusal.SqlState;
    }

    // One sign-up record and one acceptance in org A, so the append-only guard has a row to refuse.
    private async Task SeedAsync()
    {
        const string organization = "insert into public.organization (id, name, slug) values (@id, 'sign-up', @slug)";
        await Fixture.SeedAsync(organization, [("id", OrgA), ("slug", "sign-up-a")], Token);
        await Fixture.SeedAsync(organization, [("id", OrgB), ("slug", "sign-up-b")], Token);
        await Fixture.SeedAsync(
            """insert into public."user" (id, email) values (@id, 'signer@example.test')""", [("id", User)], Token);
        await Fixture.SeedAsync(Record, [("org", OrgA), ("user", User)], Token);
        await Fixture.SeedAsync(Accept, [("org", OrgA), ("user", User), ("document", "terms")], Token);
    }
}
