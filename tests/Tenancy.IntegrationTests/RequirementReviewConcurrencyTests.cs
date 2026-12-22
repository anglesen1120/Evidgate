using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.RequirementReviewTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>Moved pins and heads answer 412 writing nothing; concurrent relinks serialize to one winner.</summary>
[Trait("Category", "Docker")]
public sealed class RequirementReviewConcurrencyTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task MovedHeadOrPin_Is412ForBothRoutes_AndWritesNothing()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        var auditsBefore = await AuditCountAsync(scene);

        var relinkHead = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version1), NewKey());
        relinkHead.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        var relinkPin = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version2, scene.Version2), NewKey());
        relinkPin.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        var dismissHead = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version1, "reviewed against the old head"), NewKey());
        dismissHead.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        var dismissPin = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version2, scene.Version2, "reviewed against a moved pin"), NewKey());
        dismissPin.Status.ShouldBe(HttpStatusCode.PreconditionFailed);

        (await LinkPinAsync(scene, scene.ItemLink)).ShouldBe(scene.Version1);
        (await LinkPinAsync(scene, scene.CaseLink)).ShouldBe(scene.Version1);
        (await ReviewCountAsync(scene)).ShouldBe(0);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore);

        var relinked = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        relinked.Status.ShouldBe(HttpStatusCode.OK, relinked.ErrorMessage);
        var dismissed = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
            DismissBody(scene, scene.Version1, scene.Version2, "kept for the current head"), NewKey());
        dismissed.Status.ShouldBe(HttpStatusCode.Created, dismissed.ErrorMessage);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore + 2);
    }

    [Fact]
    public async Task TwoConcurrentRelinks_OneWinsOneAnswers412_AndAReplayIs412Not404()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        var auditsBefore = await AuditCountAsync(scene);
        var bot = new TenantBot(fixture, world);
        var blockerPid = await bot.BlockRequirementAsync(scene.Requirement);

        var first = world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        var second = world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        var both = Task.WhenAll(first, second);
        await RequirementLinkTestData.WaitUntilBlockedAsync(world, both, blockerPid);
        await bot.ReleaseRequirementAsync();

        var answers = await Task.WhenAll(first, second);
        answers.Count(answer => answer.Status == HttpStatusCode.OK).ShouldBe(1);
        answers.Count(answer => answer.Status == HttpStatusCode.PreconditionFailed).ShouldBe(1);
        var winner = answers.Single(answer => answer.Status == HttpStatusCode.OK);
        winner.Id("link_id").ShouldBe(scene.ItemLink);
        winner.Id("version_id").ShouldBe(scene.Version2);
        (await LinkPinAsync(scene, scene.ItemLink)).ShouldBe(scene.Version2);
        (await LinkCountAsync(scene)).ShouldBe(2);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore + 1);

        var replay = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        replay.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await LinkPinAsync(scene, scene.ItemLink)).ShouldBe(scene.Version2);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore + 1);
    }

    [Fact]
    public async Task RelinkToADeadTarget_Is422_AndARefusalAfterTheDeleteKeepsTheLink()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        var auditsBefore = await AuditCountAsync(scene);

        // The database is shared, so the failing trigger names this organization only.
        var trigger = $"test_refuse_link_{world.Org:N}";
        await fixture.ExecuteAsync(world.Database, $"""
            create function public.{trigger}() returns trigger language plpgsql as $$
            begin
              if new.org_id = '{world.Org:D}' then
                raise exception 'refused by test' using errcode = '23503';
              end if;
              return new;
            end $$;
            create trigger {trigger} before insert on public.requirement_link
              for each row execute function public.{trigger}();
            """);
        try
        {
            var failed = await world.Client.SendAsync(
                HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
                RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
            failed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, failed.ErrorMessage);
        }
        finally
        {
            await fixture.ExecuteAsync(
                world.Database, $"drop trigger {trigger} on public.requirement_link; drop function public.{trigger}();");
        }

        (await LinkPinAsync(scene, scene.ItemLink)).ShouldBe(scene.Version1);

        await fixture.ExecuteAsync(
            world.Database, $"update public.checklist_item set deleted_at = now() where id = '{scene.Targets.Item:D}'");
        var dead = await world.Client.SendAsync(
            HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
            RelinkBody(scene, scene.Version1, scene.Version2), NewKey());
        dead.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, dead.ErrorMessage);
        (await LinkPinAsync(scene, scene.ItemLink)).ShouldBe(scene.Version1);
        (await LinkCountAsync(scene)).ShouldBe(2);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore);
    }

    [Fact]
    public async Task SameKeyReplay_AnswersTheSameStatus_WithoutASecondWriteOrAudit()
    {
        await using var scene = await SceneAsync(fixture);
        var world = scene.World;
        var auditsBefore = await AuditCountAsync(scene);
        var relinkKey = NewKey();
        var dismissKey = NewKey();

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var relinked = await world.Client.SendAsync(
                HttpMethod.Post, LinkPath(scene, scene.ItemLink, "relink"), scene.Caller,
                RelinkBody(scene, scene.Version1, scene.Version2), relinkKey);
            relinked.Status.ShouldBe(HttpStatusCode.OK, relinked.ErrorMessage);
            var dismissed = await world.Client.SendAsync(
                HttpMethod.Post, LinkPath(scene, scene.CaseLink, "dismiss"), scene.Caller,
                DismissBody(scene, scene.Version1, scene.Version2, "kept for the current head"), dismissKey);
            dismissed.Status.ShouldBe(HttpStatusCode.Created, dismissed.ErrorMessage);
        }

        (await ReviewCountAsync(scene)).ShouldBe(1);
        (await AuditCountAsync(scene)).ShouldBe(auditsBefore + 2);
    }

    private sealed class TenantBot : IAsyncDisposable
    {
        private readonly PostgresTenancyFixture _fixture;
        private readonly RequirementTestWorld _world;
        private TenantScope? _scope;

        internal TenantBot(PostgresTenancyFixture fixture, RequirementTestWorld world)
        {
            _fixture = fixture;
            _world = world;
        }

        internal async Task<int> BlockRequirementAsync(Guid requirement)
        {
            _scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(_world.Database), _world.Org, _world.Project);
            await _scope.ExecuteAsync($"select 1 from public.requirement where id = '{requirement:D}' for update");
            return await _scope.ScalarAsync<int>("select pg_backend_pid()");
        }

        internal async Task ReleaseRequirementAsync()
        {
            if (_scope is not null)
            {
                await _scope.CommitAsync();
                await _scope.DisposeAsync();
                _scope = null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_scope is not null)
            {
                await _scope.DisposeAsync();
                _scope = null;
            }
        }
    }
}
