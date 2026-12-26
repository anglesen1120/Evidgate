using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Shared requests, worlds and test doubles for the AI admission cases.</summary>
internal static class AiCallAdmissionTestSupport
{
    internal static HealingLlmRequest Request(Guid project, string model) =>
        new(
            project,
            HealingLlmPurposes.AuthoringGeneration,
            null,
            null,
            model,
            "v1",
            AiSpendTestWorld.Payload,
            AiSpendTestWorld.ChecklistSchema);

    internal static HealingLlmResult Metered() =>
        new(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m);

    internal static Task<AiSpendTestWorld> StartHttpWorldAsync(
        PostgresTenancyFixture fixture,
        IPlatformSecretProtector protector,
        IHealingLlmProvider adapter,
        string catalog,
        ISecretProvider secrets,
        long capMicro = 100_000,
        ITaskAlertSink? alerts = null) =>
        AiSpendTestWorld.StartAsync(
            fixture,
            adapter: adapter,
            provider: HealingProviderSelection.Anthropic,
            environmentName: "Production",
            baseAddress: "https://provider.invalid/v1/",
            apiKeySecret: SecretNames.HealingLlmApiKey,
            capMicro: capMicro,
            secrets: secrets,
            alerts: alerts,
            configure: services =>
            {
                services.AddSingleton<IPlatformSecretProtector>(protector);
                services.Configure<AiModelCatalogOptions>(options =>
                {
                    options.Catalog = catalog;
                    options.CatalogVersion = "test-catalog-v1";
                });
            });
}

/// <summary>Seals test secrets with a marker a case can make unreadable.</summary>
internal sealed class TestPlatformSecretProtector : IPlatformSecretProtector
{
    internal static readonly byte[] UnreadableCiphertext = [0x00, 0xFF];

    public byte[] Protect(string group, string slot, Guid versionId, string secret) =>
        Encoding.UTF8.GetBytes($"sealed|{group}|{slot}|{versionId:D}|{secret}");

    public string Unprotect(string group, string slot, Guid versionId, byte[] ciphertext)
    {
        if (ciphertext.AsSpan().SequenceEqual(UnreadableCiphertext))
        {
            throw new CryptographicException("the test ciphertext cannot be opened");
        }

        var text = Encoding.UTF8.GetString(ciphertext);
        var prefix = $"sealed|{group}|{slot}|{versionId:D}|";
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("the test ciphertext belongs to another version");
        }

        return text[prefix.Length..];
    }
}

/// <summary>Counts environment-secret reads so a fallback after a published key cannot pass unnoticed.</summary>
internal sealed class CountingSecretStore(string? value) : ISecretProvider
{
    private int _reads;

    internal int Reads => Volatile.Read(ref _reads);

    public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        _ = Interlocked.Increment(ref _reads);
        return ValueTask.FromResult(value);
    }
}

/// <summary>Records each request and blocks exactly the configured call until released.</summary>
internal sealed class RecordingGateProvider : IHealingAdmittedProvider
{
    private readonly ConcurrentQueue<HealingLlmRequest> _requests = new();
    private readonly ConcurrentQueue<HealingProviderCall> _admitted = new();
    private readonly TaskCompletionSource<bool> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _calls;

    internal int Calls => Volatile.Read(ref _calls);

    internal int BlockAtCall { get; set; } = 1;

    internal IReadOnlyList<HealingLlmRequest> Requests => _requests.ToArray();

    internal bool Entered => _entered.Task.IsCompleted;

    internal HealingLlmResult Answer { get; set; } = AiCallAdmissionTestSupport.Metered();

    internal IReadOnlyList<HealingProviderCall> Admitted => _admitted.ToArray();

    public Task<HealingLlmResult> InvokeAsync(
        HealingLlmRequest request, HealingProviderCall admitted, CancellationToken cancellationToken)
    {
        _admitted.Enqueue(admitted);
        return InvokeAsync(request, cancellationToken);
    }

    public async Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken)
    {
        _requests.Enqueue(request);
        if (Interlocked.Increment(ref _calls) == BlockAtCall)
        {
            _entered.TrySetResult(true);
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return Answer;
    }

    internal void Release() => _release.TrySetResult(true);
}

/// <summary>Publishes and corrupts platform settings through the real definers as a fresh staff session.</summary>
internal sealed class AiSettingsPublisher : IAsyncDisposable
{
    private const string Issuer = "https://operator.ai-settings.test";

    private readonly NpgsqlConnection _connection;
    private readonly IPlatformSettings _settings;
    private readonly IPlatformSecretProtector _protector;
    private readonly byte[][] _hashes;

    private AiSettingsPublisher(
        NpgsqlConnection connection,
        IPlatformSettings settings,
        IPlatformSecretProtector protector,
        byte[][] hashes)
    {
        _connection = connection;
        _settings = settings;
        _protector = protector;
        _hashes = hashes;
    }

    internal static async Task<AiSettingsPublisher> CreateAsync(
        AiSpendTestWorld world,
        IPlatformSecretProtector protector)
    {
        var token = TestContext.Current.CancellationToken;
        var connection = await world.Fixture.OpenSuperuserAsync(world.Database.Name).ConfigureAwait(false);
        var operatorId = Guid.CreateVersion7();
        var tokenHash = RandomNumberGenerator.GetBytes(32);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "insert into public.platform_operator (id, issuer, subject, state) values (@id, @issuer, @subject, 'enabled')";
            command.Parameters.AddWithValue("id", operatorId);
            command.Parameters.AddWithValue("issuer", Issuer);
            command.Parameters.AddWithValue("subject", $"ai-{operatorId:N}");
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                insert into public.platform_operator_session
                    (operator_id, token_hash, idle_expires_at, absolute_expires_at)
                values (@operator_id, @token_hash, now() + interval '1 hour', now() + interval '1 day')
                """;
            command.Parameters.AddWithValue("operator_id", operatorId);
            command.Parameters.AddWithValue("token_hash", tokenHash);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        var settings = world.Provider.GetRequiredService<IPlatformSettings>();
        return new AiSettingsPublisher(connection, settings, protector, [tokenHash]);
    }

    internal async Task<Guid> PublishModelsAsync(
        string smallModel,
        string largeModel,
        string? providerKey = null,
        bool unreadableKey = false)
    {
        await EnsureGroupAsync(AiSettingsContract.Group).ConfigureAwait(false);
        var secrets = SecretVersions(await CurrentValuesAsync(AiSettingsContract.Group).ConfigureAwait(false));
        if (providerKey is not null || unreadableKey)
        {
            var version = Guid.CreateVersion7();
            var ciphertext = unreadableKey
                ? TestPlatformSecretProtector.UnreadableCiphertext
                : _protector.Protect(AiSettingsContract.Group, AiSettingsContract.ProviderKey, version, providerKey!);
            await StageSecretAsync(
                AiSettingsContract.Group,
                AiSettingsContract.ProviderKey,
                version,
                ciphertext).ConfigureAwait(false);
            secrets[AiSettingsContract.ProviderKey] = version;
        }

        var fields = JsonSerializer.SerializeToElement(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [AiSettingsContract.SmallModel] = smallModel,
                [AiSettingsContract.LargeModel] = largeModel,
            });
        return await PublishFieldsAsync(AiSettingsContract.Group, fields, secrets).ConfigureAwait(false);
    }

    internal async Task<Guid> PublishCapAsync(long dailyCapMicro)
    {
        await EnsureGroupAsync(AiSettingsContract.SpendGroup).ConfigureAwait(false);
        var secrets = SecretVersions(await CurrentValuesAsync(AiSettingsContract.SpendGroup).ConfigureAwait(false));
        var fields = JsonSerializer.SerializeToElement(
            new Dictionary<string, long>(StringComparer.Ordinal)
            {
                [AiSettingsContract.DailyCapMicro] = dailyCapMicro,
            });
        return await PublishFieldsAsync(AiSettingsContract.SpendGroup, fields, secrets).ConfigureAwait(false);
    }

    internal async Task CorruptPointerAsync(string group)
    {
        await EnsureGroupAsync(group).ConfigureAwait(false);
        var token = TestContext.Current.CancellationToken;
        var revision = Guid.CreateVersion7();
        await using (var command = Command(
            """
            insert into public.platform_setting_revision
                (id, group_name, seq, predecessor_id, schema_version, new_values, new_hash, actor_type, created_at)
            select @id, c.group_name,
                   (select max(r.seq) + 1 from public.platform_setting_revision r where r.group_name = c.group_name),
                   c.revision_id, 1, @values, @hash, 'system', now()
              from public.platform_setting_current c
             where c.group_name = @group
            """))
        {
            command.Parameters.AddWithValue("id", revision);
            command.Parameters.AddWithValue("group", group);
            command.Parameters.AddWithValue("values", NpgsqlDbType.Jsonb, """{"fields":{},"secrets":{}}""");
            command.Parameters.AddWithValue("hash", "sha256:" + new string('a', 64));
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        await using (var command = Command(
            "update public.platform_setting_current set revision_id = @id where group_name = @group"))
        {
            command.Parameters.AddWithValue("id", revision);
            command.Parameters.AddWithValue("group", group);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private async Task<Guid> EnsureGroupAsync(string group)
    {
        if (await CurrentAsync(group).ConfigureAwait(false) is { } existing)
        {
            return existing;
        }

        var definition = _settings.Find(group)
            ?? throw new InvalidOperationException($"no settings group '{group}' is registered");
        var values = definition.Compose(definition.BaselineFields(), new Dictionary<string, Guid>());
        var token = TestContext.Current.CancellationToken;
        await using var command = Command(
            "select evidgate.platform_setting_bootstrap(@hashes, @group, @schema, @values, @hash, @request_id)");
        AddHashes(command);
        command.Parameters.AddWithValue("group", group);
        command.Parameters.AddWithValue("schema", definition.SchemaVersion);
        command.Parameters.AddWithValue("values", NpgsqlDbType.Jsonb, values);
        command.Parameters.AddWithValue("hash", CanonicalHash.Compute(values));
        command.Parameters.AddWithValue("request_id", RequestId());
        var outcome = await command.ExecuteScalarAsync(token).ConfigureAwait(false) as string;
        if (outcome is not ("created" or "exists"))
        {
            throw new InvalidOperationException($"bootstrap for '{group}' answered '{outcome}'");
        }

        return await CurrentAsync(group).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"bootstrap for '{group}' stored no pointer");
    }

    private async Task<Guid?> CurrentAsync(string group)
    {
        await using var command = Command(
            "select revision_id from public.platform_setting_current where group_name = @group");
        command.Parameters.AddWithValue("group", group);
        var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    private async Task<JsonElement> CurrentValuesAsync(string group)
    {
        await using var command = Command(
            """
            select r.new_values::text
              from public.platform_setting_current c
              join public.platform_setting_revision r on r.group_name = c.group_name and r.id = c.revision_id
             where c.group_name = @group
            """);
        command.Parameters.AddWithValue("group", group);
        var text = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(false) as string
            ?? throw new InvalidOperationException($"settings group '{group}' has no stored value");
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static Dictionary<string, Guid> SecretVersions(JsonElement values) =>
        values.GetProperty("secrets")
            .EnumerateObject()
            .ToDictionary(pair => pair.Name, pair => pair.Value.GetGuid(), StringComparer.Ordinal);

    private async Task StageSecretAsync(string group, string slot, Guid version, byte[] ciphertext)
    {
        await using var command = Command(
            "select evidgate.platform_secret_stage(@hashes, @group, @slot, @version, @ciphertext)");
        AddHashes(command);
        command.Parameters.AddWithValue("group", group);
        command.Parameters.AddWithValue("slot", slot);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("ciphertext", ciphertext);
        var outcome = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(false) as string;
        if (outcome != "staged")
        {
            throw new InvalidOperationException($"staging a secret for '{group}' answered '{outcome}'");
        }
    }

    private async Task<Guid> PublishFieldsAsync(
        string group,
        JsonElement fields,
        IReadOnlyDictionary<string, Guid> secrets)
    {
        var definition = _settings.Find(group)
            ?? throw new InvalidOperationException($"no settings group '{group}' is registered");
        var expected = await CurrentAsync(group).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"settings group '{group}' has no current revision");
        var values = definition.Compose(fields, secrets);
        var revision = Guid.CreateVersion7();
        await using var command = Command(
            """
            select outcome, revision_id
              from evidgate.platform_setting_publish(
                   @hashes, @group, @expected, @revision, @schema, @values, @hash, @request_id)
            """);
        AddHashes(command);
        command.Parameters.AddWithValue("group", group);
        command.Parameters.AddWithValue("expected", expected);
        command.Parameters.AddWithValue("revision", revision);
        command.Parameters.AddWithValue("schema", definition.SchemaVersion);
        command.Parameters.AddWithValue("values", NpgsqlDbType.Jsonb, values);
        command.Parameters.AddWithValue("hash", CanonicalHash.Compute(values));
        command.Parameters.AddWithValue("request_id", RequestId());
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        var hasRow = await reader.ReadAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        var outcome = hasRow ? reader.GetString(0) : "no_row";
        if (outcome != "published")
        {
            throw new InvalidOperationException($"publishing '{group}' answered '{outcome}'");
        }

        return reader.GetGuid(1);
    }

    private NpgsqlCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private void AddHashes(NpgsqlCommand command) =>
        command.Parameters.Add(
            new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = _hashes });

    private static string RequestId() => "test-" + Guid.NewGuid().ToString("N");
}
