// The server's writer of healing patches against the real database and object store: what the recorded row and its
// scan task look like, that storing alone and a rolled-back record leave the database empty, and the size cap.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class PatchArtifactWriterTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private const int Cap = 64 * 1024;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Patch => Encoding.UTF8.GetBytes(
        """{"new_locator":{"name":"Save","strategy":"text"},"schema_version":1}""");

    [Fact]
    public async Task RecordAsync_StoredPatch_WritesTheReadySensitiveRowAndOneScanTask()
    {
        await using var world = await StartAsync();

        var file = await StoreAsync(world, Patch);
        await RecordAsync(world, file, commit: true);

        (await store.ReadAsync(file.ObjectKey)).ShouldBe(Patch);
        var rows = await fixture.ColumnAsync<string>(
            world.Database,
            $"select row_to_json(a)::text from public.artifact a where a.id = '{file.ArtifactId:D}'");
        using var document = JsonDocument.Parse(rows.ShouldHaveSingleItem());
        var row = document.RootElement;
        row.GetProperty("org_id").GetGuid().ShouldBe(world.Org);
        row.GetProperty("project_id").GetGuid().ShouldBe(world.Project);
        row.GetProperty("kind").GetString().ShouldBe("patch");
        row.GetProperty("state").GetString().ShouldBe("ready");
        row.GetProperty("scan_state").GetString().ShouldBe("pending");
        row.GetProperty("sensitivity").GetString().ShouldBe("sensitive");
        row.GetProperty("media_type").GetString().ShouldBe("application/json");
        row.GetProperty("object_key").GetString().ShouldBe(file.ObjectKey);
        row.GetProperty("bytes").GetInt64().ShouldBe(Patch.Length);
        row.GetProperty("checksum").GetString()
            .ShouldBe("sha256:" + Convert.ToHexStringLower(SHA256.HashData(Patch)));
        row.GetProperty("run_id").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("owner_credential_id").ValueKind.ShouldBe(JsonValueKind.Null);
        (await TasksAsync(world, file.ArtifactId)).ShouldBe(
            [$"artifact_secret_scan|evidence:artifact:{file.ArtifactId:D}:secret_scan|{file.ArtifactId:D}"]);
    }

    [Fact]
    public async Task RecordAsync_StoredPatch_IsReadByTheSecretScan()
    {
        await using var world = await StartAsync();
        var file = await StoreAsync(world, Patch);
        await RecordAsync(world, file, commit: true);

        var invoker = new TransactionlessTaskHandlerAdapter<RunArtifactSecretScanPayload>(
            world.Api.Services.GetRequiredService<RunArtifactSecretScanHandler>());
        await invoker.InvokeWithoutScopeAsync(
            JsonSerializer.Serialize(new { artifact_id = file.ArtifactId }), world.Org, Token);

        (await fixture.ScalarAsync<string>(
                world.Database, $"select scan_state from public.artifact where id = '{file.ArtifactId:D}'"))
            .ShouldBe("clean");
    }

    [Fact]
    public async Task StoreAsync_WithoutARecord_LeavesAnObjectTheSweepRecognisesAndNothingInTheDatabase()
    {
        await using var world = await StartAsync();

        var file = await StoreAsync(world, Patch);

        ArtifactKeyMinter.TryParse(file.ObjectKey, world.Org, out var parsed).ShouldBeTrue();
        parsed.ShouldBe(file.ArtifactId);
        (await store.ExistsAsync(file.ObjectKey)).ShouldBeTrue();
        (await RowsAsync(world, file.ArtifactId)).ShouldBe(0);
        (await TasksAsync(world, file.ArtifactId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task RecordAsync_RolledBackTransaction_LeavesNoRowAndNoTask()
    {
        await using var world = await StartAsync();
        var file = await StoreAsync(world, Patch);

        await RecordAsync(world, file, commit: false);

        (await RowsAsync(world, file.ArtifactId)).ShouldBe(0);
        (await TasksAsync(world, file.ArtifactId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task StoreAsync_AcceptsExactlyTheCapAndRefusesEmptyAndLargerContent()
    {
        await using var world = await StartAsync();

        (await StoreAsync(world, new byte[Cap])).Bytes.ShouldBe(Cap);

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => StoreAsync(world, new byte[Cap + 1]));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => StoreAsync(world, []));
    }

    private Task<long> RowsAsync(World world, Guid artifactId) =>
        fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.artifact where id = '{artifactId:D}'");

    private Task<IReadOnlyList<string>> TasksAsync(World world, Guid artifactId) =>
        fixture.ColumnAsync<string>(
            world.Database,
            $"""
            select task_type || '|' || idempotency_key || '|' || (payload->>'artifact_id')
              from public.outbox where org_id = '{world.Org:D}' and aggregate_id = '{artifactId:D}'
            """);

    private static async Task<StoredPatchFile> StoreAsync(World world, byte[] content)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        return await services.ServiceProvider.GetRequiredService<IPatchArtifactWriter>()
            .StoreAsync(world.Org, world.Project, content, Token);
    }

    private static async Task RecordAsync(World world, StoredPatchFile file, bool commit)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, world.Project, false, Token);
        await provider.GetRequiredService<IPatchArtifactWriter>().RecordAsync(file, Token);
        if (commit)
        {
            await scope.CommitAsync(Token);
        }
    }

    private async Task<World> StartAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.Ci(fixture.AppConnectionString(database), overrides: store.Configuration());
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("patch"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("patch"));
        return new World(api, client, database, org, project);
    }

    private sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid Org, Guid Project)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }
}
