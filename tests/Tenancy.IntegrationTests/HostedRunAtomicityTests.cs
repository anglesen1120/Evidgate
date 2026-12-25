using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance row 7: a failure injected between the inserts leaves no row anywhere and the same key can then
/// succeed, so nothing of the failed attempt survives.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunAtomicityTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task HostedRun_JobInsertFails_LeavesNoRowAndTheSameKeySucceedsAfterTheFaultIsRemoved()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, database: database.Name);
        await fixture.ExecuteAsync(
            database.Name,
            "create function public.injected_job_failure() returns trigger language plpgsql as $$ "
            + "begin raise exception 'injected job insert failure'; end $$; "
            + "create trigger injected_job_failure before insert on public.job "
            + "for each row execute function public.injected_job_failure();");
        var key = NewKey();
        var body = hosted.Body();
        // Seeding the project wrote records of its own; only the failed request must add none.
        var records = $"select count(*) from public.idempotency_record where org_id = '{hosted.Org:D}'";
        var before = await hosted.Fixture.ScalarAsync<long>(hosted.Database, records);

        var failed = await HostedRunWorld.PostAsync(hosted, body, key);

        failed.Status.ShouldBe(HttpStatusCode.InternalServerError);
        await hosted.AssertWroteNothingAsync();
        (await hosted.Fixture.ScalarAsync<long>(hosted.Database, records)).ShouldBe(before);
        await fixture.ExecuteAsync(
            database.Name,
            "drop trigger injected_job_failure on public.job; drop function public.injected_job_failure();");

        var retried = await HostedRunWorld.PostAsync(hosted, body, key);

        retried.Status.ShouldBe(HttpStatusCode.Created, retried.Body.GetRawText());
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.run where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.job where org_id = '{hosted.Org:D}'")).ShouldBe(1);
    }
}
