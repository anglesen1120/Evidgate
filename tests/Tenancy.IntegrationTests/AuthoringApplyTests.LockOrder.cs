using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The lock order a case save shares with an apply: the parent item first, then the case.</summary>
public sealed partial class AuthoringApplyTests
{
    /// <summary>While another transaction holds the item, a waiting save holds no lock on the case.</summary>
    [Theory]
    [InlineData("patch")]
    [InlineData("state")]
    public async Task CaseSave_WaitsForTheItem_BeforeItLocksTheCase(string route)
    {
        await using var world = await StartAsync();
        var (item, _) = await CreateItemAsync(world, "Pay online");
        var cases = $"/v1/projects/{world.Project:D}/authoring/manual-cases";
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            cases,
            world.Admin,
            new
            {
                checklist_item_id = item,
                title = "Pay with a card",
                steps = new[] { new { no = 1, action = "Open the cart", expected = "The cart is shown" } },
                priority = "high",
            },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var caseId = created.Id("case_id");
        var tag = $"\"{created.Body.GetProperty("version").GetInt32()}\"";
        var path = $"{cases}/{caseId:D}";

        await using var holder = await TenantScope.BeginAsync(world.OwnerConnectionString);
        var holderPid = await holder.ScalarAsync<int>("select pg_backend_pid()");
        await holder.ScalarAsync<Guid>(
            "select id from public.checklist_item where id = @id for update",
            ("id", item));

        var save = route == "patch"
            ? world.Client.SendAsync(HttpMethod.Patch, path, world.Admin, new { title = "Renamed" }, NewKey(), tag)
            : world.Client.SendAsync(HttpMethod.Post, $"{path}/state", world.Admin, new { state = "approved" }, NewKey(), tag);
        await WaitForChangeRowWaiterAsync(world, holderPid, save);

        // An apply's next step: with the item held it can still take the case, so the two cannot deadlock.
        await holder.ScalarAsync<Guid>(
            "select id from public.manual_test_case where id = @id for update nowait",
            ("id", caseId));
        await holder.CommitAsync();

        var saved = await save;
        saved.Status.ShouldBe(HttpStatusCode.OK, saved.ErrorMessage);
    }
}
