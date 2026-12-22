using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// Columns the sync adds to the connection and item tables.
public sealed partial class TrackerConnectionSchemaTests
{
    [Fact]
    public async Task Connection_RefreshClaimColumns_AreUpdatableByTheAppRole()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var id = await LiveConnectionAsync(world);
        var claim = Guid.CreateVersion7();

        await using (var scope = await AppAsync(world))
        {
            foreach (var column in new[] { "refresh_claim_id", "refresh_claim_until" })
            {
                (await _fixture.ScalarAsync<bool>(
                    world.Database,
                    $"select has_column_privilege('evidgate_app', 'public.tracker_connection', '{column}', 'UPDATE')"))
                    .ShouldBeTrue(column);
            }

            (await scope.ExecuteAsync(
                "update public.tracker_connection set refresh_claim_id = @claim, refresh_claim_until = now() + interval '2 minutes' where id = @id",
                ("claim", claim),
                ("id", id))).ShouldBe(1);
            await scope.CommitAsync();
        }

        await using (var scope = await AppAsync(world))
        {
            (await scope.ScalarAsync<bool>(
                "select refresh_claim_id = @claim and refresh_claim_until > now() from public.tracker_connection where id = @id",
                ("claim", claim),
                ("id", id))).ShouldBeTrue();
            (await scope.ExecuteAsync(
                "update public.tracker_connection set refresh_claim_id = null, refresh_claim_until = null where id = @id",
                ("id", id))).ShouldBe(1);
            await scope.CommitAsync();
        }
    }

    [Fact]
    public async Task Item_SelectionHash_IsShapeCheckedAndUpdatableByTheAppRole()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var connection = await LiveConnectionAsync(world);
        var item = await ItemAsync(world, world.Project, connection);
        var hash = "sha256:" + new string('b', 64);

        await using (var scope = await AppAsync(world))
        {
            (await scope.ScalarAsync<bool>(
                "select has_column_privilege('evidgate_app', 'public.tracker_item', 'selection_hash', 'UPDATE')"))
                .ShouldBeTrue();
            (await scope.ScalarAsync<string>(
                "select selection_hash from public.tracker_item where id = @id", ("id", item))).ShouldBeNull();
            (await scope.ExecuteAsync(
                "update public.tracker_item set selection_hash = @hash where id = @id",
                ("hash", hash),
                ("id", item))).ShouldBe(1);
            await scope.CommitAsync();
        }

        await using (var scope = await AppAsync(world))
        {
            (await scope.ScalarAsync<string>(
                "select selection_hash from public.tracker_item where id = @id", ("id", item))).ShouldBe(hash);
            (await scope.CaptureErrorAsync(
                "update public.tracker_item set selection_hash = 'sha256:short' where id = @id", ("id", item)))
                .ConstraintName.ShouldBe("tracker_item_selection_hash_check");
        }
    }
}
