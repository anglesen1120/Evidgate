using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.Testing;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// Shared arrangement of the magic-link SQL suites (migration 0167): synthetic addresses under
/// <c>example.test</c> only, owner-seeded users, organizations and memberships, and the app-role and sweep-role
/// calls to the three functions. Time comes from the database clock; cases that need an old row move it as the
/// owner instead of passing a time.
/// </summary>
[Trait("Category", "Docker")]
public abstract class MagicLinkSqlTestBase : TenantTest
{
    /// <summary>The pepper version the suites store beside the HMACs.</summary>
    protected const int PepperVersion = 3;

    /// <summary>The contract's per-address limit and window.</summary>
    protected const int DefaultLimit = 3;
    protected const int DefaultWindowSeconds = 900;
    protected const int DefaultLifetimeSeconds = 900;

    /// <summary>The audit action the issue definer appends.</summary>
    protected const string RequestedAction = "auth.magic_link_requested";

    protected MagicLinkSqlTestBase(DatabaseFixture fixture, DatabaseIsolation isolation = DatabaseIsolation.Shared)
        : base(fixture, isolation)
    {
    }

    /// <summary>The app role's data source (the production runtime role).</summary>
    protected NpgsqlDataSource AppDataSource => Fixture.AppDataSource;

    /// <summary>A fresh synthetic address.</summary>
    protected static string NewAddress(string label = "user") =>
        $"{label}-{Guid.NewGuid():N}@example.test";

    /// <summary>A deterministic 32-byte HMAC stand-in for a synthetic label.</summary>
    protected static byte[] Hash(string label) =>
        SHA256.HashData(Encoding.ASCII.GetBytes(label));

    /// <summary>A fresh random 32-byte HMAC stand-in.</summary>
    protected static byte[] FreshHash() => Hash(Guid.NewGuid().ToString("N"));

    /// <summary>Seeds one user through the owner seam.</summary>
    protected async Task<Guid> SeedUserAsync(
        string email,
        string status = "active",
        string? preferredLocale = "en")
    {
        var id = Guid.CreateVersion7();
        await Fixture.SeedAsync(
            """
            insert into public."user" (id, email, status, preferred_locale)
            values (@id, @email, @status, @preferred_locale)
            """,
            [
                ("id", id),
                ("email", email),
                ("status", status),
                ("preferred_locale", (object?)preferredLocale ?? DBNull.Value),
            ],
            Token);
        return id;
    }

    /// <summary>Seeds one organization and applies the admission columns the matrix needs.</summary>
    protected async Task<Guid> SeedOrgAsync(
        bool magicLinkEnabled = true,
        string[]? allowedEmailDomains = null,
        Guid[]? allowedEntraTenantIds = null,
        string status = "active")
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);

        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            update public.organization
               set magic_link_enabled = @enabled,
                   allowed_email_domains = @domains,
                   allowed_entra_tenant_ids = @tenants,
                   status = @status
             where id = @org
            """;
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("enabled", magicLinkEnabled);
        command.Parameters.Add(new NpgsqlParameter("domains", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = (object?)allowedEmailDomains ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("tenants", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
        {
            Value = (object?)allowedEntraTenantIds ?? DBNull.Value,
        });
        command.Parameters.AddWithValue("status", status);
        await command.ExecuteNonQueryAsync(Token);

        return org;
    }

    /// <summary>Seeds one membership of <paramref name="userId"/> in <paramref name="orgId"/>.</summary>
    protected async Task<Guid> SeedMembershipAsync(Guid orgId, Guid userId, string status = "active")
    {
        var id = Guid.CreateVersion7();
        await Fixture.SeedAsync(
            """
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (@id, @org_id, @user_id, @email, @status)
            """,
            [
                ("id", id),
                ("org_id", orgId),
                ("user_id", userId),
                ("email", $"member-{id:N}@example.test"),
                ("status", status),
            ],
            Token);
        return id;
    }

    /// <summary>Seeds an active user with a membership in one fresh organization.</summary>
    protected async Task<(Guid UserId, Guid OrgId)> SeedActiveMemberAsync(
        string? email = null,
        bool magicLinkEnabled = true,
        string[]? allowedEmailDomains = null,
        Guid[]? allowedEntraTenantIds = null,
        string userStatus = "active",
        string membershipStatus = "active",
        string orgStatus = "active")
    {
        var org = await SeedOrgAsync(magicLinkEnabled, allowedEmailDomains, allowedEntraTenantIds, orgStatus);
        var user = await SeedUserAsync(email ?? NewAddress("member"), userStatus, "en");
        await SeedMembershipAsync(org, user, membershipStatus);
        return (user, org);
    }

    /// <summary>The one row the issue definer returned.</summary>
    protected sealed record IssueResult(string Outcome, string? Recipient, string? Locale);

    /// <summary>
    /// <c>evidgate_resolve.magic_link_issue(...)</c> as the app role, no tenant setting. The function answers
    /// exactly one row for every address, known or unknown.
    /// </summary>
    protected async Task<IssueResult> IssueAsync(
        string email,
        byte[]? emailHmac = null,
        Guid? challengeId = null,
        byte[]? tokenHmac = null,
        byte[]? browserHmac = null,
        int pepperVersion = PepperVersion,
        int limit = DefaultLimit,
        int windowSeconds = DefaultWindowSeconds,
        int lifetimeSeconds = DefaultLifetimeSeconds,
        string? requestId = null,
        string? traceId = null)
    {
        await using var command = AppDataSource.CreateCommand(
            "select outcome, recipient, preferred_locale from evidgate_resolve.magic_link_issue("
            + "@email, @email_hmac, @challenge_id, @token_hmac, @browser_hmac, @pepper_version, "
            + "@limit, @window_seconds, @lifetime_seconds, @request_id, @trace_id)");
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("email_hmac", emailHmac ?? Hash("throttle:" + email));
        command.Parameters.AddWithValue("challenge_id", challengeId ?? Guid.CreateVersion7());
        command.Parameters.AddWithValue("token_hmac", tokenHmac ?? FreshHash());
        command.Parameters.AddWithValue("browser_hmac", browserHmac ?? FreshHash());
        command.Parameters.AddWithValue("pepper_version", pepperVersion);
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.AddWithValue("window_seconds", windowSeconds);
        command.Parameters.AddWithValue("lifetime_seconds", lifetimeSeconds);
        command.Parameters.Add(new NpgsqlParameter("request_id", NpgsqlDbType.Text)
        {
            Value = (object?)requestId ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("trace_id", NpgsqlDbType.Text)
        {
            Value = (object?)traceId ?? DBNull.Value,
        });

        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue("issue always returns one row");
        var outcome = reader.GetString(0);
        var recipient = await reader.IsDBNullAsync(1, Token) ? null : reader.GetString(1);
        var locale = await reader.IsDBNullAsync(2, Token) ? null : reader.GetString(2);
        (await reader.ReadAsync(Token)).ShouldBeFalse("issue returns exactly one row");

        return new IssueResult(outcome, recipient, locale);
    }

    /// <summary><c>evidgate_resolve.magic_link_consume(bytea, bytea)</c> as the app role, one row.</summary>
    protected async Task<(string Outcome, Guid? UserId)> ConsumeAsync(byte[] tokenHmac, byte[] browserHmac)
    {
        await using var command = AppDataSource.CreateCommand(
            "select outcome, user_id from evidgate_resolve.magic_link_consume(@token_hmac, @browser_hmac)");
        command.Parameters.AddWithValue("token_hmac", tokenHmac);
        command.Parameters.AddWithValue("browser_hmac", browserHmac);

        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue("consume always returns one row");
        var outcome = reader.GetString(0);
        var userId = await reader.IsDBNullAsync(1, Token) ? (Guid?)null : reader.GetGuid(1);
        (await reader.ReadAsync(Token)).ShouldBeFalse("consume returns exactly one row");

        return (outcome, userId);
    }

    /// <summary>Seeds one live challenge through the owner seam.</summary>
    protected async Task<Guid> SeedLiveChallengeAsync(Guid userId, byte[] tokenHmac, byte[] browserHmac)
    {
        var id = Guid.CreateVersion7();
        await OwnerExecuteAsync(
            """
            insert into public.magic_link_challenge
                (id, user_id, token_hmac, browser_hmac, pepper_version, expires_at)
            values (@id, @user_id, @token_hmac, @browser_hmac, @pepper_version, now() + interval '10 minutes')
            """,
            ("id", id),
            ("user_id", userId),
            ("token_hmac", tokenHmac),
            ("browser_hmac", browserHmac),
            ("pepper_version", PepperVersion));
        return id;
    }

    /// <summary>Seeds one challenge that expired fifteen minutes ago, respecting the lifetime check.</summary>
    protected async Task<Guid> SeedExpiredChallengeAsync(Guid userId, byte[] tokenHmac, byte[] browserHmac)
    {
        var createdAt = DateTimeOffset.UtcNow.AddMinutes(-25);
        var expiresAt = createdAt.AddMinutes(10);
        var id = Guid.CreateVersion7();
        await OwnerExecuteAsync(
            """
            insert into public.magic_link_challenge
                (id, user_id, token_hmac, browser_hmac, pepper_version, created_at, expires_at)
            values (@id, @user_id, @token_hmac, @browser_hmac, @pepper_version, @created_at, @expires_at)
            """,
            ("id", id),
            ("user_id", userId),
            ("token_hmac", tokenHmac),
            ("browser_hmac", browserHmac),
            ("pepper_version", PepperVersion),
            ("created_at", createdAt),
            ("expires_at", expiresAt));
        return id;
    }

    /// <summary>Runs one statement as the owner.</summary>
    protected async Task<int> OwnerExecuteAsync(string sql, params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>One scalar on the owner connection.</summary>
    protected async Task<T> OwnerScalarAsync<T>(string sql, params (string Name, object Value)[] values)
    {
        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>One scalar as the sweep role the scheduled task runs under.</summary>
    protected async Task<T> SchedScalarAsync<T>(string sql, params (string Name, object Value)[] values)
    {
        var database = new NpgsqlConnectionStringBuilder(Fixture.AppConnectionString).Database!;
        await using var connection = await Fixture.OpenSuperuserAsync(database, Token);
        await using (var role = new NpgsqlCommand("set role evidgate_worker_sched", connection))
        {
            await role.ExecuteNonQueryAsync(Token);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>Runs one statement as the app role and returns the refusal it must raise.</summary>
    protected async Task<PostgresException> AppRefusalAsync(
        string sql,
        params (string Name, object Value)[] values)
    {
        await using var command = AppDataSource.CreateCommand(sql);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token));
    }

    /// <summary>One stored audit row of an organization, read as the owner for bookkeeping.</summary>
    protected sealed record AuditEntry(
        long Seq,
        string Action,
        string ActorType,
        string ActorId,
        string? ObjectType,
        string? ObjectId,
        string Metadata,
        string? RequestId,
        string? TraceId);

    /// <summary>Every audit row of one organization in chain order.</summary>
    protected async Task<IReadOnlyList<AuditEntry>> AuditRowsAsync(Guid orgId)
    {
        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select seq, action, actor_type, actor_id, object_type, object_id, metadata::text,
                   request_id, trace_id
              from public.audit_log
             where org_id = @org
             order by seq
            """;
        command.Parameters.AddWithValue("org", orgId);

        var rows = new List<AuditEntry>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            rows.Add(new AuditEntry(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                await reader.IsDBNullAsync(4, Token) ? null : reader.GetString(4),
                await reader.IsDBNullAsync(5, Token) ? null : reader.GetString(5),
                reader.GetString(6),
                await reader.IsDBNullAsync(7, Token) ? null : reader.GetString(7),
                await reader.IsDBNullAsync(8, Token) ? null : reader.GetString(8)));
        }

        return rows;
    }

    /// <summary>Recomputes one organization's audit chain with the production verifier.</summary>
    protected async Task<AuditChainFinding?> VerifyChainAsync(Guid orgId)
    {
        await using var scope = await Fixture.BeginTenantScopeAsync(
            orgId, readOnlyTransaction: true, cancellationToken: Token);

        return await new AuditChainVerifier(scope.Db).VerifyAsync(orgId, Token);
    }
}
