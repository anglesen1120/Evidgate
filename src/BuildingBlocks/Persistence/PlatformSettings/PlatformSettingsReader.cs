using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.BuildingBlocks.Persistence.PlatformSettings;

/// <summary>What a business consumer reads settings through. Nothing here writes.</summary>
public interface IPlatformSettings
{
    /// <summary>The registered group of this name, or null.</summary>
    PlatformSettingsGroup? Find(string group);

    /// <summary>The revision this process last applied, reading it first if it has none.</summary>
    ValueTask<PlatformSettingsSnapshot?> CurrentAsync(string group, CancellationToken cancellationToken);

    /// <summary>
    /// The revision in force now, read at this call. Null when it cannot be read or used: a consumer whose work
    /// depends on the value refuses then, it does not fall back to an older one.
    /// </summary>
    ValueTask<PlatformSettingsSnapshot?> RequireFreshAsync(string group, CancellationToken cancellationToken);

    /// <summary>The secret a snapshot's slot names, or null when it has none or it cannot be opened.</summary>
    ValueTask<string?> ReadSecretAsync(
        PlatformSettingsSnapshot snapshot, string slot, CancellationToken cancellationToken);

    /// <summary>
    /// One named secret version, for work that began under an earlier revision: null once the version is retired
    /// (no longer active or superseded) or cannot be opened.
    /// </summary>
    ValueTask<string?> ReadSecretVersionAsync(
        string group, string slot, Guid version, CancellationToken cancellationToken);
}

internal sealed partial class PlatformSettingsReader : IPlatformSettings
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly FrozenDictionary<string, PlatformSettingsGroup> _groups;
    private readonly IPlatformSecretProtector? _protector;
    private readonly TimeProvider _clock;
    private readonly ILogger<PlatformSettingsReader> _logger;
    private readonly ConcurrentDictionary<string, PlatformSettingsSnapshot> _applied = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _driftChecked = new(StringComparer.Ordinal);

    // A caller may hold a tenant transaction while this takes a second pooled connection, so the wait is short.
    private static readonly TimeSpan PointerReadTimeout = TimeSpan.FromSeconds(5);

    public PlatformSettingsReader(
        NpgsqlDataSource dataSource,
        IEnumerable<PlatformSettingsGroup> groups,
        IEnumerable<IPlatformSecretProtector> protectors,
        TimeProvider clock,
        ILogger<PlatformSettingsReader> logger)
    {
        _dataSource = dataSource;
        // A second declaration of a name throws here: two shapes for one group cannot both validate it.
        _groups = groups.ToDictionary(group => group.Name, StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal);
        _protector = protectors.FirstOrDefault();
        _clock = clock;
        _logger = logger;
    }

    internal IReadOnlyCollection<string> GroupNames => _groups.Keys;

    public PlatformSettingsGroup? Find(string group) => _groups.GetValueOrDefault(group);

    public async ValueTask<PlatformSettingsSnapshot?> CurrentAsync(string group, CancellationToken cancellationToken) =>
        _applied.TryGetValue(group, out var held)
            ? held
            : await RequireFreshAsync(group, cancellationToken).ConfigureAwait(false);

    public async ValueTask<PlatformSettingsSnapshot?> RequireFreshAsync(
        string group, CancellationToken cancellationToken)
    {
        var definition = Require(group);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(PointerReadTimeout);
        try
        {
            var read = await ReadPointerAsync(definition, bounded.Token).ConfigureAwait(false);
            if (read.Snapshot is null)
            {
                LogUnusable(group);
                PlatformSettingsMetrics.RecordRefreshFailed();
                return null;
            }

            return Apply(read.Snapshot, read.CommittedAt);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogReadFailed(exception, group);
            PlatformSettingsMetrics.RecordRefreshFailed();
            return null;
        }
    }

    public async ValueTask<string?> ReadSecretAsync(
        PlatformSettingsSnapshot snapshot, string slot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.SecretVersion(slot) is { } version
            ? await ReadSecretVersionAsync(snapshot.Group, slot, version, cancellationToken).ConfigureAwait(false)
            : null;
    }

    public async ValueTask<string?> ReadSecretVersionAsync(
        string group, string slot, Guid version, CancellationToken cancellationToken)
    {
        if (_protector is null)
        {
            return null;
        }

        try
        {
            await using var command = _dataSource.CreateCommand(
                "select evidgate.platform_secret_read(@group, @slot, @version)");
            command.Parameters.AddWithValue("group", group);
            command.Parameters.AddWithValue("slot", slot);
            command.Parameters.AddWithValue("version", version);

            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is byte[] ciphertext
                ? _protector.Unprotect(group, slot, version, ciphertext)
                : null;
        }
        catch (Exception exception) when (exception is NpgsqlException or CryptographicException or TimeoutException)
        {
            LogReadFailed(exception, group);
            PlatformSettingsMetrics.RecordRefreshFailed();
            return null;
        }
    }

    /// <summary>Re-reads every registered group's pointer.</summary>
    internal async Task RefreshAllAsync(CancellationToken cancellationToken)
    {
        foreach (var group in _groups.Keys)
        {
            await RequireFreshAsync(group, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Warns for each configuration key that was changed after its value became the group's first revision and now
    /// differs from the stored value in force, so the change does nothing. Keys only: no value is logged. A group is
    /// checked once; one that could not be read is tried again at the next call.
    /// </summary>
    internal async Task ReportConfigurationDriftAsync(CancellationToken cancellationToken)
    {
        foreach (var definition in _groups.Values)
        {
            if (_driftChecked.ContainsKey(definition.Name))
            {
                continue;
            }

            try
            {
                var read = await ReadPointerAsync(definition, cancellationToken).ConfigureAwait(false);
                _driftChecked[definition.Name] = true;
                if (read.Snapshot is null || read.First is not { } first
                    || (definition.AwaitsSecret
                        && definition.SecretSlots.All(slot => read.Snapshot.SecretVersion(slot.Name) is null)))
                {
                    continue;
                }

                var configured = definition.BaselineFields();
                foreach (var field in definition.Fields)
                {
                    var value = configured.GetProperty(field.Name);
                    // A stored "nothing published" leaves the configured value in force, so nothing is ignored.
                    if (first.TryGetProperty(field.Name, out var captured)
                        && !JsonElement.DeepEquals(value, captured)
                        && !read.Snapshot.Matches(field.Name, value)
                        && !read.Snapshot.Leaves(field))
                    {
                        LogConfigurationIgnored(field.ConfigurationKey);
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogReadFailed(exception, definition.Name);
            }
        }
    }

    private PlatformSettingsGroup Require(string group) =>
        Find(group) ?? throw new InvalidOperationException($"no settings group '{group}' is registered");

    // Monotonic: a late, repeated or slower read never moves this process back to an older revision.
    private PlatformSettingsSnapshot Apply(PlatformSettingsSnapshot read, DateTimeOffset? committedAt)
    {
        while (true)
        {
            if (!_applied.TryGetValue(read.Group, out var held))
            {
                if (_applied.TryAdd(read.Group, read))
                {
                    return read;
                }
            }
            else if (read.Sequence <= held.Sequence)
            {
                return held;
            }
            else if (_applied.TryUpdate(read.Group, read, held))
            {
                if (committedAt is { } at)
                {
                    PlatformSettingsMetrics.RecordApplied(_clock.GetUtcNow() - at);
                }

                return read;
            }
        }
    }

    private async Task<PointerRead> ReadPointerAsync(
        PlatformSettingsGroup definition, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand(
            "select revision_id, seq, schema_version, new_values, first_values, created_at "
            + "from evidgate.platform_setting_effective(@group)");
        command.Parameters.AddWithValue("group", definition.Name);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var baseline = new PlatformSettingsSnapshot(
                definition.Name, null, 0, definition.BaselineFields(), new Dictionary<string, Guid>());
            return new PointerRead(definition.Validate(definition.BaselineFields()).Count == 0 ? baseline : null, null, null);
        }

        using var values = JsonDocument.Parse(reader.GetString(3));
        using var first = JsonDocument.Parse(reader.GetString(4));
        var fields = values.RootElement.GetProperty("fields");
        if (reader.GetInt32(2) != definition.SchemaVersion || definition.Validate(fields).Count != 0)
        {
            return new PointerRead(null, null, null);
        }

        var secrets = values.RootElement.GetProperty("secrets")
            .EnumerateObject()
            .ToDictionary(slot => slot.Name, slot => slot.Value.GetGuid(), StringComparer.Ordinal);
        var snapshot = new PlatformSettingsSnapshot(
            definition.Name, reader.GetGuid(0), reader.GetInt64(1), fields.Clone(), secrets);
        var committedAt = await reader.GetFieldValueAsync<DateTimeOffset>(5, cancellationToken).ConfigureAwait(false);

        return new PointerRead(snapshot, first.RootElement.GetProperty("fields").Clone(), committedAt);
    }

    [LoggerMessage(EventId = 2780, Level = LogLevel.Error,
        Message = "platform settings group {Group} has a current value this build cannot use")]
    private partial void LogUnusable(string group);

    [LoggerMessage(EventId = 2781, Level = LogLevel.Warning,
        Message = "platform settings group {Group} could not be read")]
    private partial void LogReadFailed(Exception exception, string group);

    [LoggerMessage(EventId = 2782, Level = LogLevel.Warning,
        Message = "configuration key {ConfigurationKey} changed after its value was stored as a platform setting; the stored setting applies")]
    private partial void LogConfigurationIgnored(string configurationKey);

    private readonly record struct PointerRead(
        PlatformSettingsSnapshot? Snapshot, JsonElement? First, DateTimeOffset? CommittedAt);
}
