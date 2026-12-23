using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The real consumer surface of a host and the reads that prove a secret or an applied snapshot.</summary>
internal static class SettingsConsumer
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static IPlatformSettings Of(OperatorHttpTestHost host) =>
        host.Services.GetRequiredService<IPlatformSettings>();

    internal static async Task<string?> ReadFreshSecretAsync(
        OperatorHttpTestHost host,
        string slot = PlatformSettingsGroups.SecretSlot,
        string group = PlatformSettingsGroups.Default)
    {
        var settings = Of(host);
        var snapshot = await settings.RequireFreshAsync(group, Token);
        return snapshot is null ? null : await settings.ReadSecretAsync(snapshot, slot, Token);
    }

    internal static async Task<string?> ReadFreshSecretAsync(
        IPlatformSettings settings,
        string slot = PlatformSettingsGroups.SecretSlot,
        string group = PlatformSettingsGroups.Default)
    {
        var snapshot = await settings.RequireFreshAsync(group, Token);
        return snapshot is null ? null : await settings.ReadSecretAsync(snapshot, slot, Token);
    }

    internal static async Task<string?> ReadAppliedSecretAsync(
        OperatorHttpTestHost host,
        string slot = PlatformSettingsGroups.SecretSlot,
        string group = PlatformSettingsGroups.Default)
    {
        var settings = Of(host);
        var snapshot = await settings.CurrentAsync(group, Token);
        return snapshot is null ? null : await settings.ReadSecretAsync(snapshot, slot, Token);
    }

    internal static Task<bool> WaitForAppliedAsync(
        OperatorHttpTestHost host,
        long sequence,
        TimeSpan timeout,
        string group = PlatformSettingsGroups.Default) =>
        SettingsDb.WaitUntilAsync(
            async () => (await Of(host).CurrentAsync(group, Token))?.Sequence == sequence,
            timeout);
}

/// <summary>Captures the process's activities and Evidgate metrics so a marker scan covers traces and metrics too.</summary>
internal sealed class TelemetryCapture : IDisposable
{
    private readonly ConcurrentQueue<string> _texts = new();
    private readonly ActivityListener _activities;
    private readonly MeterListener _meters;

    internal TelemetryCapture()
    {
        _activities = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = Capture,
            ActivityStopped = Capture,
        };
        ActivitySource.AddActivityListener(_activities);

        _meters = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (string.Equals(instrument.Meter.Name, "Evidgate", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                    _texts.Enqueue(instrument.Meter.Name + "/" + instrument.Name);
                }
            },
        };
        _meters.SetMeasurementEventCallback<long>(CaptureMetric);
        _meters.SetMeasurementEventCallback<double>(CaptureMetric);
        _meters.SetMeasurementEventCallback<int>(CaptureMetric);
        _meters.SetMeasurementEventCallback<float>(CaptureMetric);
        _meters.Start();
    }

    internal IReadOnlyList<string> Texts => _texts.ToArray();

    public void Dispose()
    {
        _activities.Dispose();
        _meters.Dispose();
    }

    private void Capture(Activity activity)
    {
        _texts.Enqueue(activity.DisplayName);
        _texts.Enqueue(activity.OperationName);
        if (activity.StatusDescription is { Length: > 0 } description)
        {
            _texts.Enqueue(description);
        }

        foreach (var tag in activity.TagObjects)
        {
            _texts.Enqueue(tag.Key);
            _texts.Enqueue(Format(tag.Value));
        }

        foreach (var item in activity.Events)
        {
            _texts.Enqueue(item.Name);
            foreach (var tag in item.Tags)
            {
                _texts.Enqueue(tag.Key);
                _texts.Enqueue(Format(tag.Value));
            }
        }

        foreach (var baggage in activity.Baggage)
        {
            _texts.Enqueue(baggage.Key);
            _texts.Enqueue(Format(baggage.Value));
        }
    }

    private void CaptureMetric<T>(
        Instrument instrument, T measurement, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
    {
        _texts.Enqueue(instrument.Name);
        _texts.Enqueue(Format(measurement));
        foreach (var tag in tags)
        {
            _texts.Enqueue(tag.Key);
            _texts.Enqueue(Format(tag.Value));
        }
    }

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}

/// <summary>A whole-schema marker scan as the superuser, so RLS never hides a leaked row.</summary>
internal static class SettingsScan
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<long> ScanForMarkerAsync(DatabaseFixture database, string marker)
    {
        var databaseName = new NpgsqlConnectionStringBuilder(database.OwnerConnectionString).Database!;
        await using var connection = await database.OpenSuperuserAsync(databaseName, Token);

        var textHits = await CountAsync(
            connection,
            """
            select coalesce(sum(s.hits), 0)::bigint
              from (
                select (xpath('/row/c/text()', query_to_xml(
                    format('select count(*) as c from %I.%I where %I::text ilike %L',
                           c.table_schema, c.table_name, c.column_name, @pattern),
                    false, false, '')))[1]::text::bigint as hits
                  from information_schema.columns c
                  join information_schema.tables t
                    on t.table_schema = c.table_schema and t.table_name = c.table_name
                 where c.table_schema = 'public'
                   and t.table_type = 'BASE TABLE'
                   and c.data_type in ('text', 'character varying', 'jsonb', 'json')
              ) s
            """,
            ("@pattern", "%" + marker + "%"));

        var markerHex = Convert.ToHexStringLower(Encoding.UTF8.GetBytes(marker));
        var byteHits = await CountAsync(
            connection,
            """
            select coalesce(sum(s.hits), 0)::bigint
              from (
                select (xpath('/row/c/text()', query_to_xml(
                    format('select count(*) as c from %I.%I where position(decode(%L, ''hex'') in %I) > 0',
                           c.table_schema, c.table_name, @hex, c.column_name),
                    false, false, '')))[1]::text::bigint as hits
                  from information_schema.columns c
                  join information_schema.tables t
                    on t.table_schema = c.table_schema and t.table_name = c.table_name
                 where c.table_schema = 'public'
                   and t.table_type = 'BASE TABLE'
                   and c.data_type = 'bytea'
              ) s
            """,
            ("@hex", markerHex));

        return textHits + byteHits;
    }

    internal static async Task<long[]> SuperuserCountsAsync(
        DatabaseFixture database, string sql, params (string Name, object Value)[] parameters)
    {
        var databaseName = new NpgsqlConnectionStringBuilder(database.OwnerConnectionString).Database!;
        await using var connection = await database.OpenSuperuserAsync(databaseName, Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(Token);
        await reader.ReadAsync(Token);
        var counts = new long[reader.FieldCount];
        for (var index = 0; index < counts.Length; index++)
        {
            counts[index] = reader.GetInt64(index);
        }

        return counts;
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql, (string Name, string Value) parameter)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }
}

/// <summary>Database triggers injected by the admin connection: one refusal path per publish stage.</summary>
internal static class SettingsFaults
{
    internal static Task InjectAuditFailureAsync(OperatorHttpTestHost host) =>
        InjectAuditFailureAsync(host, PlatformSettingsGroups.Default);

    /// <summary>Fails the audit row of every publish of <paramref name="group"/> (a declared group name, never user input).</summary>
    internal static Task InjectAuditFailureAsync(OperatorHttpTestHost host, string group) => host.ExecuteSuperuserSqlAsync(
        """
        create or replace function public.settings_fail_audit() returns trigger
        language plpgsql set search_path = '' as $$
        begin
          if new.action = 'platform_setting.publish' and new.setting_group = '__GROUP__' then
            raise exception 'injected audit failure' using errcode = '23514';
          end if;
          return new;
        end
        $$;
        drop trigger if exists settings_fail_audit on public.platform_operator_audit;
        create trigger settings_fail_audit before insert on public.platform_operator_audit
          for each row execute function public.settings_fail_audit();
        """.Replace("__GROUP__", group, StringComparison.Ordinal));

    internal static Task InjectNoticeFailureAsync(OperatorHttpTestHost host) => host.ExecuteSuperuserSqlAsync(
        """
        create or replace function public.settings_fail_notice() returns trigger
        language plpgsql set search_path = '' as $$
        begin
          if new.group_name = 'test.settings' then
            raise exception 'injected notice failure' using errcode = '23514';
          end if;
          return new;
        end
        $$;
        drop trigger if exists settings_fail_notice on public.platform_setting_notice;
        create trigger settings_fail_notice before insert on public.platform_setting_notice
          for each row execute function public.settings_fail_notice();
        """);

    internal static Task InjectCommitFailureAsync(OperatorHttpTestHost host) => host.ExecuteSuperuserSqlAsync(
        """
        create or replace function public.settings_fail_commit() returns trigger
        language plpgsql set search_path = '' as $$
        begin
          if new.group_name = 'test.settings' then
            raise exception 'injected commit failure' using errcode = '23514';
          end if;
          return new;
        end
        $$;
        drop trigger if exists settings_fail_commit on public.platform_setting_current;
        create constraint trigger settings_fail_commit after update on public.platform_setting_current
          deferrable initially deferred for each row execute function public.settings_fail_commit();
        """);

    internal static Task RemoveAsync(OperatorHttpTestHost host) => host.ExecuteSuperuserSqlAsync(
        """
        drop trigger if exists settings_fail_audit on public.platform_operator_audit;
        drop trigger if exists settings_fail_notice on public.platform_setting_notice;
        drop trigger if exists settings_fail_commit on public.platform_setting_current;
        drop function if exists public.settings_fail_audit();
        drop function if exists public.settings_fail_notice();
        drop function if exists public.settings_fail_commit();
        """);
}

/// <summary>Runs the real retire handler over the admin connection so the sweep is proven, not reimplemented.</summary>
internal static class SettingsRetire
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task RunAsync(DatabaseFixture database)
    {
        var handler = new PlatformSecretRetireTaskHandler(
            new WorkerSchedSource(database),
            NullLogger<PlatformSecretRetireTaskHandler>.Instance);
        await handler.HandleAsync(new PlatformSecretRetirePayload(100), null, Token);
    }

    private sealed class WorkerSchedSource(DatabaseFixture database) : IWorkerSchedDataSource
    {
        public async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
        {
            var databaseName = new NpgsqlConnectionStringBuilder(database.OwnerConnectionString).Database!;
            var connection = await database.OpenSuperuserAsync(databaseName, cancellationToken);
            await using var switchRole = connection.CreateCommand();
            switchRole.CommandText = "set role evidgate_worker_sched";
            await switchRole.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
    }
}
