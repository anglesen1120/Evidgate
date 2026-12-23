using System.Net;
using Evidgate.Modules.Catalog.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Dismissing a pending identity: a decision with no case, kept out of the pending list, repeatable, re-bindable later
/// and refused once the row is bound.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportDismissTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private Task<CaseImportWorld> StartAsync() => CaseImportWorld.StartAsync(_fixture, hosts);

    [Fact]
    public async Task Dismiss_StaysOutOfPending_ReoccurrenceIgnored_BindLaterWorks_RepeatDismiss200_DismissBound409()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "dismissed"));
        var caseId = (await world.RegisterCasesAsync(("tests/a.py", "case-a")))[0];
        var row = (await world.RowsAsync()).Single();

        var dismissed = await world.DismissAsync(row.Id);

        CaseImportWorld.ShouldBeStatus(dismissed, HttpStatusCode.OK);
        dismissed.Body.GetProperty("id").GetGuid().ShouldBe(row.Id);
        dismissed.Body.GetProperty("state").GetString().ShouldBe("mapped");
        dismissed.Body.GetProperty("dismissed").GetBoolean().ShouldBeTrue();
        var stored = (await world.RowsAsync()).Single();
        stored.State.ShouldBe("mapped");
        stored.CaseId.ShouldBeNull();
        (await world.Fixture.ScalarAsync<Guid>(world.Database, $"select resolved_by from public.case_import_identity where id = '{row.Id:D}'"))
            .ShouldBe(world.User);

        var pending = await world.ListAsync();

        CaseImportWorld.ShouldBeStatus(pending, HttpStatusCode.OK);
        pending.Body.GetProperty("items").GetArrayLength().ShouldBe(0);
        var mapped = await world.ListAsync(query: "state=mapped");
        mapped.Body.GetProperty("items").EnumerateArray().Single().GetProperty("dismissed").GetBoolean().ShouldBeTrue();

        var again = await world.RecordAsync(new ObservedCaseIdentity("suite", "dismissed"));
        again.ShouldBe(0);
        (await world.RowsAsync()).Count.ShouldBe(1);
        (await world.ListAsync()).Body.GetProperty("items").GetArrayLength().ShouldBe(0);

        var repeatedDismiss = await world.DismissAsync(row.Id);

        CaseImportWorld.ShouldBeStatus(repeatedDismiss, HttpStatusCode.OK);
        (await world.RowsAsync()).Single().Version.ShouldBe(stored.Version);

        var bound = await world.ResolveAsync(row.Id, caseId);

        CaseImportWorld.ShouldBeStatus(bound, HttpStatusCode.OK);
        var boundRow = (await world.RowsAsync()).Single();
        boundRow.CaseId.ShouldBe(caseId);
        boundRow.State.ShouldBe("mapped");

        var dismissBound = await world.DismissAsync(row.Id);

        CaseImportWorld.ShouldBeStatus(dismissBound, HttpStatusCode.Conflict, "mapping_conflict");
        (await world.RowsAsync()).Single().CaseId.ShouldBe(caseId);
    }
}
