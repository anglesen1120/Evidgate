using System.Net;
using System.Text;
using Evidgate.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// One migrated database, one real Api host over it (the production composition, Production environment),
/// every signal capture, and the ledger. Sign-in helpers live in <see cref="CanaryWorld"/>'s partial file; the
/// planters use only the members documented here.
/// </summary>
internal sealed partial class CanaryWorld : IAsyncDisposable
{
    private readonly TestDatabase _database;
    private readonly List<HttpClient> _clients = [];

    private CanaryWorld(
        PostgresFixture postgres,
        TestDatabase database,
        CanaryEnvironment environment,
        EvidgateApiFactory host,
        CapturingLoggerProvider logs,
        CanarySignals signals)
    {
        Postgres = postgres;
        _database = database;
        Environment = environment;
        Host = host;
        Logs = logs;
        Signals = signals;
    }

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal PostgresFixture Postgres { get; }

    internal CanaryEnvironment Environment { get; }

    internal EvidgateApiFactory Host { get; }

    internal CapturingLoggerProvider Logs { get; }

    internal CanarySignals Signals { get; }

    internal CanaryLedger Ledger { get; } = new();

    /// <summary>Anonymous client for the customer origin (no cookies kept, no redirects followed).</summary>
    internal HttpClient Tenant { get; private set; } = null!;

    /// <summary>Anonymous client for the operator origin.</summary>
    internal HttpClient OperatorClient { get; private set; } = null!;

    /// <summary>The superuser connection string of this world's database (reads bypass RLS).</summary>
    internal string SuperuserConnectionString => Postgres.AdminConnectionString(_database.Name);

    internal static async Task<CanaryWorld> CreateAsync(PostgresFixture postgres, IReadOnlyList<CanaryPlanter> planters)
    {
        var database = await postgres.CreateMigratedDatabaseAsync();
        var environment = CanaryEnvironment.Create(postgres, database);
        await GrantOperatorRolesAsync(postgres, database, environment);

        var setup = new CanaryHostSetup(environment.Configuration);
        foreach (var planter in planters)
        {
            planter.Configure(setup);
        }

        var logs = new CapturingLoggerProvider();
        var signals = new CanarySignals();
        var host = new EvidgateApiFactory(
            database.AppConnectionString,
            logs,
            services =>
            {
                // Every level, whatever the host's own filter rules say: the scan must see Debug and Trace lines too.
                services.AddLogging(logging =>
                {
                    logging.SetMinimumLevel(LogLevel.Trace);
                    logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Trace);
                });
                foreach (var configure in setup.Services)
                {
                    configure(services);
                }
            },
            managementPort: null,
            extraConfiguration: setup.Configuration);

        var world = new CanaryWorld(postgres, database, environment, host, logs, signals);
        world.StartClients(logs);
        foreach (var canary in environment.Canaries)
        {
            world.Ledger.Register(canary);
        }

        return world;
    }

    private void StartClients(CapturingLoggerProvider logs)
    {
        var stderr = Console.Error;
        var stdout = Console.Out;
        using var console = new StringWriter();
        Console.SetError(console);
        Console.SetOut(console);
        try
        {
            Tenant = NewClient(CanaryEnvironment.CustomerOrigin);
            OperatorClient = NewClient(CanaryEnvironment.OperatorOrigin);
        }
        catch (ObjectDisposedException start)
        {
            // A host that fails to start surfaces only as a disposed provider; its own error lines say why.
            var why = logs.Entries.Where(entry => entry.Level >= LogLevel.Error)
                .Select(entry => $"{entry.Category}: {entry.Message} {entry.Exception}");
            throw new InvalidOperationException("the canary host did not start: " + string.Join("\n", why) + "\nconsole: " + console, start);
        }
        finally
        {
            Console.SetError(stderr);
            Console.SetOut(stdout);
        }
    }

    /// <summary>Registers one canary in the ledger and returns it.</summary>
    internal Canary Register(Canary canary) => Ledger.Register(canary);

    /// <summary>A canary for a value the host generated and returned once; the answer that carries it is exempt from the body scan.</summary>
    internal Canary Issued(Reply reply, string secretClass, string name, string value)
    {
        var canary = Ledger.Register(Canary.Of(secretClass, name, value));
        reply.Issues.Add(canary.ToString());

        return canary;
    }

    /// <summary>
    /// A generated <c>scheme_prefix_secret</c> token (or <c>whsec_</c> secret): registers the whole string and the
    /// secret half the code HMACs or keys with, each exempting only the response that issues it. A leak of the half
    /// alone (a log of "the secret part") must not slip past the full-string search.
    /// </summary>
    internal Canary IssuedWithHalf(Reply reply, string secretClass, string name, string full)
    {
        var canary = Issued(reply, secretClass, name, full);
        var half = SecretHalf(full) ?? throw new InvalidOperationException($"{secretClass}/{name} has no secret half to register");
        var halfCanary = Ledger.Register(half.Bytes is { } bytes
            ? Canary.OfKey(secretClass, name + "-secret-half", half.Text, bytes)
            : Canary.Of(secretClass, name + "-secret-half", half.Text));
        reply.Issues.Add(halfCanary.ToString());

        return canary;
    }

    /// <summary>The part of a token the server keys on: the 43-character secret after the 12-character prefix, or after <c>whsec_</c> (also as decoded bytes).</summary>
    internal static (string Text, byte[]? Bytes)? SecretHalf(string full)
    {
        const string signing = "whsec_";
        if (full.StartsWith(signing, StringComparison.Ordinal))
        {
            var text = full[signing.Length..];
            Span<byte> buffer = new byte[text.Length];

            return (text, Convert.TryFromBase64String(text, buffer, out var written) ? buffer[..written].ToArray() : null);
        }

        // scheme_prefix(12)_secret(43): the scheme may hold an underscore itself and the secret may too, so count from the end.
        const int secretLength = 43;
        const int prefixLength = 12;
        var tail = secretLength + 1 + prefixLength + 1;

        return full.Length > tail && full[^(secretLength + 1)] == '_' && full[^tail] == '_' ? (full[^secretLength..], null) : null;
    }

    /// <summary>
    /// Stops every process-wide listener (after one flush of the observable instruments) and disposes the host and
    /// its clients. What was captured stays readable; the database stays up for the scan.
    /// </summary>
    internal void StopHost()
    {
        Signals.Stop();
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        Host.Dispose();
    }

    /// <summary>
    /// Sends one request through the real host and records the answer. With an actor the request carries its
    /// cookie pair, XSRF header and origin; a bearer token goes in through <paramref name="tweak"/>.
    /// </summary>
    internal async Task<Reply> SendAsync(
        string label,
        CanaryActor? actor,
        HttpMethod method,
        string path,
        string? json = null,
        Action<HttpRequestMessage>? tweak = null,
        HttpClient? client = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        actor?.Apply(request);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        tweak?.Invoke(request);
        var http = actor?.Client ?? client ?? Tenant;
        using var response = await http.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        var headers = string.Join(
            "\n",
            response.Headers.Concat(response.Content.Headers)
                .Where(header => !string.Equals(header.Key, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
                .Select(header => header.Key + ": " + string.Join(",", header.Value)));
        var reply = new Reply(label, method, path, response.StatusCode, body, headers)
        {
            ETag = response.Headers.ETag?.Tag,
            SetCookies = response.Headers.TryGetValues("Set-Cookie", out var cookies) ? [.. cookies] : [],
        };
        Ledger.Add(reply);

        return reply;
    }

    /// <summary>Runs one statement as the superuser.</summary>
    internal async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(SuperuserConnectionString);
        await connection.OpenAsync(Token);
        await using var command = Bind(connection, sql, parameters);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>Runs one query as the superuser and returns each row's columns as objects.</summary>
    internal async Task<List<object?[]>> QueryAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(SuperuserConnectionString);
        await connection.OpenAsync(Token);
        await using var command = Bind(connection, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(Token))
        {
            var row = new object?[reader.FieldCount];
            for (var index = 0; index < row.Length; index++)
            {
                row[index] = await reader.IsDBNullAsync(index, Token) ? null : reader.GetValue(index);
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>One count as the superuser (<c>select count(*) ...</c>).</summary>
    internal async Task<long> CountAsync(string sql, params (string Name, object? Value)[] parameters) =>
        (long)(await QueryAsync(sql, parameters))[0][0]!;

    public async ValueTask DisposeAsync()
    {
        StopHost();
        await _database.DisposeAsync();
    }

    private HttpClient NewClient(string origin)
    {
        var client = Host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(origin, UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });
        _clients.Add(client);

        return client;
    }

    private static NpgsqlCommand Bind(NpgsqlConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static async Task GrantOperatorRolesAsync(PostgresFixture postgres, TestDatabase database, CanaryEnvironment environment)
    {
        // The roles are cluster-wide but exist per container, and only this world logs in as them.
        await using var connection = new NpgsqlConnection(postgres.AdminConnectionString(database.Name));
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            $"alter role evidgate_operator_auth login password '{environment.OperatorAuthPassword}'; "
            + $"alter role evidgate_operator login password '{environment.OperatorDataPassword}'",
            connection);
        await command.ExecuteNonQueryAsync(Token);
    }
}
