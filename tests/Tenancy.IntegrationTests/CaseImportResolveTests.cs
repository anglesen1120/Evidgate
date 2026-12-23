using System.Net;
using System.Text.Json;
using Evidgate.Modules.Catalog.Contracts;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Binding a pending identity: once, idempotently, refused with <c>mapping_conflict</c> for another case or a case
/// already bound elsewhere, <c>422</c> for a case that cannot be bound, and one winner under a forced overlap.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportResolveTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<CaseImportWorld> StartAsync() => CaseImportWorld.StartAsync(_fixture, hosts);

    [Fact]
    public async Task Resolve_BindsOnce_RepeatIs200_AnotherCaseOrAlreadyBoundCaseIs409()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "one"), new ObservedCaseIdentity("suite", "two"));
        var cases = await world.RegisterCasesAsync(("tests/a.py", "case-a"), ("tests/b.py", "case-b"));
        var rows = await world.RowsAsync();
        var one = rows.Single(row => row.Name == "one");
        var two = rows.Single(row => row.Name == "two");

        var bound = await world.ResolveAsync(one.Id, cases[0]);

        CaseImportWorld.ShouldBeStatus(bound, HttpStatusCode.OK);
        var mapped = (await world.RowsAsync()).Single(row => row.Id == one.Id);
        mapped.State.ShouldBe("mapped");
        mapped.CaseId.ShouldBe(cases[0]);

        var repeat = await world.ResolveAsync(one.Id, cases[0]);

        CaseImportWorld.ShouldBeStatus(repeat, HttpStatusCode.OK);
        (await world.RowsAsync()).Single(row => row.Id == one.Id).Version.ShouldBe(mapped.Version);

        var otherCase = await world.ResolveAsync(one.Id, cases[1]);

        CaseImportWorld.ShouldBeStatus(otherCase, HttpStatusCode.Conflict, "mapping_conflict");
        (await world.RowsAsync()).Single(row => row.Id == one.Id).CaseId.ShouldBe(cases[0]);

        var alreadyBound = await world.ResolveAsync(two.Id, cases[0]);

        CaseImportWorld.ShouldBeStatus(alreadyBound, HttpStatusCode.Conflict, "mapping_conflict");
        (await world.RowsAsync()).Single(row => row.Id == two.Id).State.ShouldBe("unmapped");
    }

    [Fact]
    public async Task Resolve_TwoConcurrentResolvers_ForcedOverlap_HasOneWinnerAndTheLoserGets409()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "race"));
        var cases = await world.RegisterCasesAsync(("tests/a.py", "case-a"), ("tests/b.py", "case-b"));
        var row = (await world.RowsAsync()).Single();

        var (connection, transaction, pid) = await world.HoldRowAsync(row.Id);
        await using var _ = connection;
        await using var __ = transaction;
        var first = world.ResolveAsync(row.Id, cases[0]);
        var second = world.ResolveAsync(row.Id, cases[1]);
        await world.WaitForWaitersAsync(pid, 2);
        first.IsCompleted.ShouldBeFalse("both resolves park on the held row lock");
        second.IsCompleted.ShouldBeFalse("both resolves park on the held row lock");

        await transaction.CommitAsync(Token);

        var answers = await Task.WhenAll(first, second);
        answers.Count(answer => answer.Status == HttpStatusCode.OK).ShouldBe(1, string.Join(" | ", answers.Select(a => a.Body.ToString())));
        var loser = answers.Single(answer => answer.Status != HttpStatusCode.OK);
        loser.Status.ShouldBe(HttpStatusCode.Conflict);
        loser.ErrorCode.ShouldBe("mapping_conflict");

        var winnerCase = answers[0].Status == HttpStatusCode.OK ? cases[0] : cases[1];
        var stored = (await world.RowsAsync()).Single();
        stored.State.ShouldBe("mapped");
        stored.CaseId.ShouldBe(winnerCase);
        (await world.CountAsync("case_identity_source", $"case_id = '{winnerCase:D}' and source = 'imported'")).ShouldBe(1);
        (await world.CountAsync("audit_log", "action = 'case_import.resolve'")).ShouldBe(1);
    }

    [Fact]
    public async Task Resolve_RetiredForeignProjectAndForeignOrgCases_Return422()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "unbindable"));
        var row = (await world.RowsAsync()).Single();
        var ours = await world.RegisterCasesAsync(("tests/a.py", "case-a"));
        await _fixture.ExecuteAsync(world.Database, $"update public.test_case set status = 'archived' where id = '{ours[0]:D}'");

        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("sib"));
        var siblingCase = await world.RegisterCasesInAsync(world.Org, sibling, ("tests/s.py", "sib-case"));
        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("rival"));
        var otherProject = await CreateProjectAsync(world.Client, otherUser, otherOrg, Unique.Slug("theirs"));
        var foreignCase = await world.RegisterCasesInAsync(otherOrg, otherProject, ("tests/f.py", "foreign-case"));

        foreach (var caseId in new[] { ours[0], siblingCase[0], foreignCase[0], Guid.CreateVersion7() })
        {
            var answer = await world.ResolveAsync(row.Id, caseId);

            CaseImportWorld.ShouldBeStatus(answer, HttpStatusCode.UnprocessableEntity);
            answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
                .ShouldContain(detail => detail.GetProperty("path").GetString() == "/case_id"
                    && detail.GetProperty("reason").GetString() == "case_not_found");
        }

        (await world.RowsAsync()).Single().State.ShouldBe("unmapped");
    }

    [Fact]
    public async Task Create_Returns201New_200Existing_409ForAnotherCase_AndValidatesInput()
    {
        await using var world = await StartAsync();
        var cases = await world.RegisterCasesAsync(("tests/a.py", "case-a"), ("tests/b.py", "case-b"));

        var created = await world.CreateAsync("suite", "pre-registered", cases[0]);

        CaseImportWorld.ShouldBeStatus(created, HttpStatusCode.Created);
        created.Id().ShouldBe((await world.RowsAsync()).Single().Id);
        (await world.RowsAsync()).Single().CaseId.ShouldBe(cases[0]);

        var existing = await world.CreateAsync("suite", "pre-registered", cases[0]);

        CaseImportWorld.ShouldBeStatus(existing, HttpStatusCode.OK);
        (await world.CountAsync("case_import_identity")).ShouldBe(1);

        var conflict = await world.CreateAsync("suite", "pre-registered", cases[1]);

        CaseImportWorld.ShouldBeStatus(conflict, HttpStatusCode.Conflict, "mapping_conflict");

        var badProducer = await world.Client.SendAsync(
            HttpMethod.Post,
            world.Path,
            world.Admin,
            new { producer_id = "Bad Producer", suite_key = "suite", name = "x", case_id = cases[0] },
            NewKey());

        CaseImportWorld.ShouldBeStatus(badProducer, HttpStatusCode.UnprocessableEntity);
        var badName = await world.Client.SendAsync(
            HttpMethod.Post,
            world.Path,
            world.Admin,
            new { producer_id = CaseImportWorld.Producer, suite_key = "suite", name = "line\nbreak", case_id = cases[0] },
            NewKey());

        CaseImportWorld.ShouldBeStatus(badName, HttpStatusCode.UnprocessableEntity);
        (await world.RowsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Resolve_ConflictedRow_MapsItAndWritesOneImportedSource()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity(string.Empty, "dup"));
        var cases = await world.RegisterCasesAsync(("tests/a.py", "dup"), ("tests/b.py", "dup"));
        var conflicted = (await world.RowsAsync()).Single();
        conflicted.State.ShouldBe("conflicted");

        var answer = await world.ResolveAsync(conflicted.Id, cases[1]);

        CaseImportWorld.ShouldBeStatus(answer, HttpStatusCode.OK);
        var mapped = (await world.RowsAsync()).Single();
        mapped.State.ShouldBe("mapped");
        mapped.CaseId.ShouldBe(cases[1]);
        (await world.CountAsync("case_identity_source", "source = 'imported'")).ShouldBe(1);
    }

    [Fact]
    public async Task Resolve_ZeroCaseIdWithDismiss_IsRefusedAndDecidesNothing()
    {
        await using var world = await StartAsync();
        await world.RecordAsync(new ObservedCaseIdentity("suite", "zero"));
        var row = (await world.RowsAsync()).Single();

        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/case-import-mappings/{row.Id}/resolve",
            world.Admin,
            new { case_id = Guid.Empty, action = "dismiss" },
            NewKey());

        CaseImportWorld.ShouldBeStatus(answer, HttpStatusCode.UnprocessableEntity);
        (await world.RowsAsync()).Single().State.ShouldBe("unmapped");
    }
}
