using System.Net;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.Testing;
using Identity.IntegrationTests.Operators.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Defaults;

/// <summary>
/// AC3 over the real operator settings route and the real organization routes: each organization copies the
/// platform default in force when it is created, existing and explicitly seeded rows never change, a tenant
/// admin keeps the switch, and a publish racing a creation commits one value per organization.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkDefaultOrganizationTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Default_false_creates_A_false_restore_true_creates_B_true_and_seeded_rows_stay()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = NewHost(world);
        var actor = await world.SignInOperatorAsync(host);
        using var client = host.CreateTenantClient();
        var (user, email) = await SeedCreatorAsync(host);
        var seededTrue = await MagicLinkDefaultHttp.SeedOrganizationAsync(host, true, "seed-true");
        var seededFalse = await MagicLinkDefaultHttp.SeedOrganizationAsync(host, false, "seed-false");

        var baseline = await SettingsApi.ViewAsync(actor, MagicLinkDefaultSetting.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        baseline.Fields.GetProperty("default_enabled").GetBoolean().ShouldBeTrue("the initial platform default is true");

        var off = await SettingsApi.PublishAsync(
            actor, baseline.ETag, MagicLinkDefaultSetting.PublishJson(false), MagicLinkDefaultSetting.Group);
        off.Status.ShouldBe(HttpStatusCode.OK);
        off.Fields.GetProperty("default_enabled").GetBoolean().ShouldBeFalse();
        var orgA = await MagicLinkDefaultHttp.CreateOrganizationAsync(client, user, email, Slug("org-a"));
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, orgA))
            .ShouldBeFalse("organization A was created while the default was false");

        var on = await SettingsApi.PublishAsync(
            actor, off.ETag, MagicLinkDefaultSetting.PublishJson(true), MagicLinkDefaultSetting.Group);
        on.Status.ShouldBe(HttpStatusCode.OK);
        on.Fields.GetProperty("default_enabled").GetBoolean().ShouldBeTrue();
        var orgB = await MagicLinkDefaultHttp.CreateOrganizationAsync(client, user, email, Slug("org-b"));
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, orgB))
            .ShouldBeTrue("organization B was created while the default was true");

        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, orgA))
            .ShouldBeFalse("a later default never rewrites an existing organization");
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, seededTrue)).ShouldBeTrue();
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, seededFalse)).ShouldBeFalse();
    }

    [Fact]
    public async Task Tenant_admin_edit_survives_later_default_revisions()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = NewHost(world);
        var actor = await world.SignInOperatorAsync(host);
        using var client = host.CreateTenantClient();
        var (user, email) = await SeedCreatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor, MagicLinkDefaultSetting.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        var org = await MagicLinkDefaultHttp.CreateOrganizationAsync(client, user, email, Slug("admin-edit"));
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, org)).ShouldBeTrue();
        var read = await MagicLinkDefaultHttp.ReadOrganizationAsync(client, user, email, org);
        read.Status.ShouldBe(HttpStatusCode.OK);
        var patched = await MagicLinkDefaultHttp.PatchMagicLinkAsync(client, user, email, org, read.ETag!, false);
        patched.Status.ShouldBe(HttpStatusCode.OK);
        patched.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeFalse();

        var off = await SettingsApi.PublishAsync(
            actor, baseline.ETag, MagicLinkDefaultSetting.PublishJson(false), MagicLinkDefaultSetting.Group);
        off.Status.ShouldBe(HttpStatusCode.OK);
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, org))
            .ShouldBeFalse("the tenant admin's explicit false survives the default going false");

        var on = await SettingsApi.PublishAsync(
            actor, off.ETag, MagicLinkDefaultSetting.PublishJson(true), MagicLinkDefaultSetting.Group);
        on.Status.ShouldBe(HttpStatusCode.OK);
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, org))
            .ShouldBeFalse("the tenant admin's explicit false survives the default returning true");

        var readAgain = await MagicLinkDefaultHttp.ReadOrganizationAsync(client, user, email, org);
        var reEnabled = await MagicLinkDefaultHttp.PatchMagicLinkAsync(
            client, user, email, org, readAgain.ETag!, true);
        reEnabled.Status.ShouldBe(HttpStatusCode.OK);
        var offAgain = await SettingsApi.PublishAsync(
            actor, on.ETag, MagicLinkDefaultSetting.PublishJson(false), MagicLinkDefaultSetting.Group);
        offAgain.Status.ShouldBe(HttpStatusCode.OK);
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, org))
            .ShouldBeTrue("the tenant admin's explicit true survives a later default going false");
    }

    [Fact]
    public async Task Publish_racing_a_creation_commits_one_value_per_organization()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = NewHost(world);
        var actor = await world.SignInOperatorAsync(host);
        using var client = host.CreateTenantClient();
        var (user, email) = await SeedCreatorAsync(host);

        var baseline = await SettingsApi.ViewAsync(actor, MagicLinkDefaultSetting.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var off = await SettingsApi.PublishAsync(
            actor, baseline.ETag, MagicLinkDefaultSetting.PublishJson(false), MagicLinkDefaultSetting.Group);
        off.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database, MagicLinkDefaultSetting.Group);

        using var gate = new SemaphoreSlim(0);
        var publish = Task.Run(
            async () =>
            {
                await gate.WaitAsync(TestContext.Current.CancellationToken);
                return await SettingsApi.PublishAsync(
                    actor, off.ETag, MagicLinkDefaultSetting.PublishJson(true), MagicLinkDefaultSetting.Group);
            },
            TestContext.Current.CancellationToken);
        var creations = Enumerable.Range(0, 4)
            .Select(index => Task.Run(
                async () =>
                {
                    await gate.WaitAsync(TestContext.Current.CancellationToken);
                    return await MagicLinkDefaultHttp.CreateOrganizationAsync(
                        client, user, email, Slug("race-" + index));
                },
                TestContext.Current.CancellationToken))
            .ToArray();

        gate.Release(creations.Length + 1);
        var created = await Task.WhenAll(creations);
        var published = await publish;
        published.Status.ShouldBe(HttpStatusCode.OK);
        created.Distinct().Count().ShouldBe(created.Length);

        var after = await SettingsDb.StateAsync(world.Database, MagicLinkDefaultSetting.Group);
        after.Revisions.ShouldBe(before.Revisions + 1);
        after.CurrentRevision.ShouldBe(published.RevisionId);
        foreach (var org in created)
        {
            // Every racing creation committed one of the two committed defaults (false before, true after).
            (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, org))
                .ShouldBeOneOf(false, true);
        }

        var later = await MagicLinkDefaultHttp.CreateOrganizationAsync(client, user, email, Slug("after-race"));
        (await MagicLinkDefaultHttp.OrganizationMagicLinkAsync(world.Database, later))
            .ShouldBeTrue("a creation after the winning publish takes the committed true");
    }

    [Fact]
    public async Task Invalid_body_and_stale_precondition_and_old_sign_in_leave_the_revision_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = NewHost(world);
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor, MagicLinkDefaultSetting.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database, MagicLinkDefaultSetting.Group);

        var invalid = new (string Body, HttpStatusCode Status, string Code)[]
        {
            ("{not-json", HttpStatusCode.BadRequest, "request_invalid"),
            ("""{"fields":{"default_enabled":"yes"}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            ("""{"fields":{}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
            ("""{"fields":{"default_enabled":false,"unknown":true}}""", HttpStatusCode.UnprocessableEntity, "request_invalid"),
        };
        foreach (var attempt in invalid)
        {
            var answer = await SettingsApi.PublishAsync(
                actor, baseline.ETag, attempt.Body, MagicLinkDefaultSetting.Group);
            answer.Status.ShouldBe(attempt.Status, attempt.Body);
            answer.ErrorCode.ShouldBe(attempt.Code, attempt.Body);
            (await SettingsDb.StateAsync(world.Database, MagicLinkDefaultSetting.Group)).ShouldBe(before);
        }

        var off = await SettingsApi.PublishAsync(
            actor, baseline.ETag, MagicLinkDefaultSetting.PublishJson(false), MagicLinkDefaultSetting.Group);
        off.Status.ShouldBe(HttpStatusCode.OK);
        var published = await SettingsDb.StateAsync(world.Database, MagicLinkDefaultSetting.Group);
        published.Revisions.ShouldBe(before.Revisions + 1);

        var stale = await SettingsApi.PublishAsync(
            actor, baseline.ETag, MagicLinkDefaultSetting.PublishJson(true), MagicLinkDefaultSetting.Group);
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.ErrorCode.ShouldBe("precondition_failed");
        (await SettingsDb.StateAsync(world.Database, MagicLinkDefaultSetting.Group)).ShouldBe(published);

        await OperatorSignInAge.AgeAsync(host, actor.Subject, TimeSpan.FromMinutes(16));
        var refused = await SettingsApi.PublishAsync(
            actor, off.ETag, MagicLinkDefaultSetting.PublishJson(true), MagicLinkDefaultSetting.Group);
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("sign_in_required");
        (await SettingsDb.StateAsync(world.Database, MagicLinkDefaultSetting.Group)).ShouldBe(published);
    }

    private static OperatorHttpTestHost NewHost(SettingsWorld world) =>
        world.NewHost(new SettingsHostConfig
        {
            Services = services => services.AddSingleton<ICallerAuthenticator, HeaderMemberAuthenticator>(),
        });

    private static async Task<(Guid UserId, string Email)> SeedCreatorAsync(OperatorHttpTestHost host)
    {
        var user = Guid.CreateVersion7();
        var email = $"founder-{user:N}@example.test";
        await MagicLinkDefaultHttp.SeedUserAsync(host, user, email);
        return (user, email);
    }

    private static string Slug(string prefix) =>
        prefix + "-" + Guid.CreateVersion7().ToString("N")[^8..];
}
