using Evidgate.Testing;
using Identity.IntegrationTests.Operators.Http;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The database half of the mail test without the HTTP surface: the transition guard, the table and function grants
/// of every role, and the re-created publish definer requiring a recent sign-in for the mail settings group.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MailDiagnosticSqlTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Transition_guard_ends_a_queued_row_once_and_refuses_terminal_changes_and_deletes()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var ended = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        var waiting = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());

        await SettingsDb.ExecuteAsync(
            world.Database,
            "update public.mail_diagnostic set state = 'provider_accepted', finished_at = now() where id = @id",
            ("id", ended));

        (await SqlStateAsync(() => SettingsDb.ExecuteAsync(
                world.Database,
                "update public.mail_diagnostic set state = 'failed', failure_code = 'provider_refused', finished_at = now() where id = @id",
                ("id", ended)))).ShouldBe("23514");
        (await SqlStateAsync(() => SettingsDb.ExecuteAsync(
                world.Database,
                "update public.mail_diagnostic set failure_code = 'provider_refused' where id = @id",
                ("id", ended)))).ShouldBe("23514");
        (await SqlStateAsync(() => SettingsDb.ExecuteAsync(
                world.Database, "delete from public.mail_diagnostic where id = @id", ("id", ended)))).ShouldBe("23514");
        (await SqlStateAsync(() => SettingsDb.ExecuteAsync(
                world.Database,
                "update public.mail_diagnostic set state = 'queued' where id = @id",
                ("id", waiting)))).ShouldBe("23514");

        await SettingsDb.ExecuteAsync(
            world.Database,
            "update public.mail_diagnostic set state = 'failed', failure_code = 'provider_refused', finished_at = now() where id = @id",
            ("id", waiting));
        (await SettingsDb.ScalarAsync<string>(
            world.Database, "select state from public.mail_diagnostic where id = @id", ("id", waiting))).ShouldBe("failed");
    }

    [Fact]
    public async Task A_test_whose_task_ran_out_of_attempts_reads_as_failed_until_the_task_is_replayed()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var id = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());

        await SetTaskStateAsync(world, id, "dead_letter");

        var dead = await world.GetAsync(id);
        dead.Json.GetProperty("state").GetString().ShouldBe("failed", dead.Body);
        dead.Json.GetProperty("failure_code").GetString().ShouldBe("attempts_exhausted", dead.Body);

        await SetTaskStateAsync(world, id, "queued");

        var replayed = await world.GetAsync(id);
        replayed.Json.GetProperty("state").GetString().ShouldBe("queued", replayed.Body);

        await SettingsDb.ExecuteAsync(
            world.Database,
            "delete from public.task where idempotency_key = @key",
            ("key", "mail.diagnostic:" + id.ToString("D")));

        var swept = await world.GetAsync(id);
        swept.Json.GetProperty("state").GetString().ShouldBe("failed", swept.Body);
    }

    private static Task SetTaskStateAsync(MailDiagnosticWorld world, Guid id, string state) =>
        SettingsDb.ExecuteAsync(
            world.Database,
            "update public.task set state = @state where idempotency_key = @key",
            ("state", state),
            ("key", "mail.diagnostic:" + id.ToString("D")));

    [Fact]
    public async Task Every_role_holds_only_its_own_functions_and_nothing_directly()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var id = MailDiagnosticWorld.AcceptedId(await world.RequestAsync());
        var hashes = await world.SessionHashAsync();

        // The app role: no table privilege, no operator definer, its own read and finish work.
        await using (var connection = await world.Database.AppDataSource.OpenConnectionAsync(Token))
        {
            (await ScalarStringAsync(connection, "select current_user")).ShouldBe("evidgate_app");
            (await SqlStateAsync(() => ScalarLongAsync(connection, "select count(*) from public.mail_diagnostic")))
                .ShouldBe("42501");
            (await SqlStateAsync(() => ScalarLongAsync(
                    connection,
                    "select count(*) from evidgate.mail_diagnostic_view(@h, @id)",
                    new NpgsqlParameter("h", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = new[] { hashes } },
                    new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id }))).ShouldBe("42501");
            (await SqlStateAsync(() => ScalarLongAsync(
                    connection,
                    "select count(*) from evidgate.mail_diagnostic_request(@h, @r, 'evidgate', null)",
                    new NpgsqlParameter("h", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = new[] { hashes } },
                    new NpgsqlParameter("r", NpgsqlDbType.Uuid) { Value = world.Revision }))).ShouldBe("42501");

            (await ScalarStringAsync(connection, "select state from evidgate.mail_diagnostic_read(@id)",
                new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id })).ShouldBe("queued");
            (await ScalarBoolAsync(
                connection,
                "select evidgate.mail_diagnostic_finish(@id, 'provider_accepted', null)",
                new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id })).ShouldBeTrue();
            (await ScalarBoolAsync(
                connection,
                "select evidgate.mail_diagnostic_finish(@id, 'failed', 'provider_refused')",
                new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id })).ShouldBeFalse("a finished row is not ended twice");
        }

        // The operator-auth role: no table privilege, its view works, the worker pair and the request stay closed.
        await using (var connection = world.OperatorAuthConnection())
        {
            await connection.OpenAsync(Token);
            (await ScalarStringAsync(connection, "select current_user")).ShouldBe("evidgate_operator_auth");
            (await SqlStateAsync(() => ScalarLongAsync(connection, "select count(*) from public.mail_diagnostic")))
                .ShouldBe("42501");
            (await ScalarLongAsync(
                    connection,
                    "select count(*) from evidgate.mail_diagnostic_view(@h, @id)",
                    new NpgsqlParameter("h", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = new[] { hashes } },
                    new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id })).ShouldBe(1);
            (await SqlStateAsync(() => ScalarBoolAsync(
                    connection,
                    "select evidgate.mail_diagnostic_finish(@id, 'failed', 'provider_refused')",
                    new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id }))).ShouldBe("42501");
            (await SqlStateAsync(() => ScalarStringAsync(
                    connection,
                    "select state from evidgate.mail_diagnostic_read(@id)",
                    new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id }))).ShouldBe("42501");
        }
    }

    [Fact]
    public async Task Publish_of_the_mail_group_asks_for_a_recent_sign_in_even_without_a_secret_change()
    {
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var hashes = await world.SessionHashAsync();
        await using var operatorAuth = world.OperatorAuthConnection();
        await operatorAuth.OpenAsync(Token);

        var current = world.Revision;
        var (values, hash) = await CurrentAsync(world, "mail.provider");
        (await PublishAsync(operatorAuth, hashes, "mail.provider", current, values, hash))
            .ShouldBe("published", "positive control: a fresh sign-in publishes with no secret change");

        var (next, _) = await CurrentRevisionAsync(world, "mail.provider");
        next.ShouldNotBe(current);
        var (nextValues, nextHash) = await CurrentAsync(world, "mail.provider");
        await OperatorSignInAge.AgeAsync(world.Host, world.Operator.Subject, TimeSpan.FromMinutes(16));

        (await PublishAsync(operatorAuth, hashes, "mail.provider", next, nextValues, nextHash))
            .ShouldBe("sign_in_required");
        var (after, _) = await CurrentRevisionAsync(world, "mail.provider");
        after.ShouldBe(next, "the refused publish moved no pointer");
    }

    private static async Task<string> PublishAsync(
        NpgsqlConnection connection,
        byte[] hash,
        string group,
        Guid expected,
        string values,
        string newHash)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "select outcome from evidgate.platform_setting_publish(@h, @group, @expected, @new, 1, cast(@values as jsonb), @hash, null)";
        command.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = new[] { hash } });
        command.Parameters.Add(new NpgsqlParameter("group", NpgsqlDbType.Text) { Value = group });
        command.Parameters.Add(new NpgsqlParameter("expected", NpgsqlDbType.Uuid) { Value = expected });
        command.Parameters.Add(new NpgsqlParameter("new", NpgsqlDbType.Uuid) { Value = Guid.CreateVersion7() });
        command.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Text) { Value = values });
        command.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Text) { Value = newHash });
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }

    private static async Task<(string Values, string Hash)> CurrentAsync(MailDiagnosticWorld world, string group)
    {
        await using var connection = await SettingsDb.OwnerConnectionAsync(world.Database);
        var values = await SettingsDb.ScalarAsync<string>(
            connection,
            """
            select r.new_values::text
              from public.platform_setting_current c
              join public.platform_setting_revision r on r.id = c.revision_id
             where c.group_name = @group
            """,
            ("group", group));
        var hash = await SettingsDb.ScalarAsync<string>(
            connection,
            """
            select r.new_hash
              from public.platform_setting_current c
              join public.platform_setting_revision r on r.id = c.revision_id
             where c.group_name = @group
            """,
            ("group", group));
        return (values, hash);
    }

    private static async Task<(Guid Revision, long Sequence)> CurrentRevisionAsync(MailDiagnosticWorld world, string group)
    {
        await using var connection = await SettingsDb.OwnerConnectionAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select c.revision_id, r.seq
              from public.platform_setting_current c
              join public.platform_setting_revision r on r.id = c.revision_id
             where c.group_name = @group
            """;
        command.Parameters.AddWithValue("group", group);
        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue();
        return (reader.GetGuid(0), reader.GetInt64(1));
    }

    private static async Task<string> SqlStateAsync(Func<Task> run)
    {
        try
        {
            await run();
            return string.Empty;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    private static async Task<string> ScalarStringAsync(
        NpgsqlConnection connection, string sql, params NpgsqlParameter[] parameters)
    {
        await using var command = Command(connection, sql, parameters);
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection, string sql, params NpgsqlParameter[] parameters)
    {
        await using var command = Command(connection, sql, parameters);
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    private static async Task<bool> ScalarBoolAsync(
        NpgsqlConnection connection, string sql, params NpgsqlParameter[] parameters)
    {
        await using var command = Command(connection, sql, parameters);
        return (bool)(await command.ExecuteScalarAsync(Token))!;
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, NpgsqlParameter[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        return command;
    }
}
