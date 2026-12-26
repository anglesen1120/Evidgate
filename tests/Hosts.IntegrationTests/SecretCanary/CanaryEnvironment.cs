using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Npgsql;

namespace Hosts.IntegrationTests.SecretCanary;

/// <summary>
/// The secrets no route can set: they enter the host through configuration. This class gives each one a
/// synthetic value in the host configuration (so it is scanned for like the route-set ones) and keeps the
/// inventory name to canary mapping, so the inventory test can fail when a name is neither covered nor given
/// a reason.
/// </summary>
internal sealed class CanaryEnvironment
{
    internal const string OperatorOrigin = "https://operator.evidgate.test";
    internal const string CustomerOrigin = "https://customer.evidgate.test";
    internal const string OperatorClientId = "canary-operator-client.apps.googleusercontent.com";
    internal const string HostedDomain = "canary-staff.test";

    private CanaryEnvironment()
    {
    }

    /// <summary>The host configuration: base keys, every env-injected secret that is configurable, and the operator roles.</summary>
    internal Dictionary<string, string?> Configuration { get; } = new(StringComparer.Ordinal);

    /// <summary>Every synthetic env value, registered by the world as a canary.</summary>
    internal List<Canary> Canaries { get; } = [];

    /// <summary>Inventory secret name to the canary that stands for it in the scan.</summary>
    internal Dictionary<string, Canary> Covered { get; } = new(StringComparer.Ordinal);

    /// <summary>The session pepper bytes the host hashes cookies with (the operator session is minted against it).</summary>
    internal byte[] SessionPepper { get; private set; } = [];

    /// <summary>Passwords the database roles were given for this world, set by <see cref="CanaryWorld"/>.</summary>
    internal string OperatorAuthPassword { get; private set; } = string.Empty;

    internal string OperatorDataPassword { get; private set; } = string.Empty;

    /// <summary>
    /// Inventory names the scan cannot plant, each with the reason. A name is in exactly one of
    /// <see cref="Covered"/> and this map, or the inventory test fails.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> NotReachable { get; } = CreateReasons().ToDictionary(
        pair => pair.Key, pair => pair.Value + " " + WorkerSideNotCovered, StringComparer.Ordinal);

    /// <summary>Paths that run in the Worker host or after a hand-off, where this API-host world does not look.</summary>
    internal const string WorkerSideNotCovered =
        "Not covered anywhere in this suite: webhook delivery signing, mail dispatch body, tracker provider calls and token refresh, "
        + "AI generation with the provider key, and the task.last_error text those paths write.";

    private static Dictionary<string, string> CreateReasons() => new(StringComparer.Ordinal)
    {
        ["EVIDGATE_OWNER_PASSWORD"] = "the owner role's password is never given to the API host (it connects as the app role; the migrator is a separate process), so the value is only scanned for, not configured",
        ["EVIDGATE_WORKER_PASSWORD"] = "the worker role's password is never given to the API host (the Worker host reads it), so the value is only scanned for, not configured",
        ["EVIDGATE__TASKS__WORKERCONNECTIONSTRING"] = "read by the Worker host only; the API host under test is not given it, and the value is only scanned for",
        ["EVIDGATE__OIDC__ENTRA__CLIENTSECRET"] = "same options and token-call code path as the Google pair, which is configured and scanned; Entra needs a tenant and issuer set this world does not stand up",
        ["EVIDGATE__TRACKERS__JIRACLOUD__CLIENTSECRET"] = "same options and token-call code path as the Linear secret, which is configured and scanned; only one tracker is stood up",
        ["EVIDGATE__OBJECT__ACCESSKEY"] = "setting the object store keys turns the store on and the host would dial an S3 endpoint this world does not run",
        ["EVIDGATE__OBJECT__SECRETKEY"] = "setting the object store keys turns the store on and the host would dial an S3 endpoint this world does not run",
        ["EVIDGATE__TASKS__SWEEPCONNECTIONSTRING"] = "names a second database login (the sweep role) the host would open; the test cluster has no such login and the sweep runs in the Worker host, not this API host",
        ["EVIDGATE__DEVLOGIN__SECRET"] = "dev sign-in is mapped only in a Development host; this host runs as Production and is not given the value, so nothing here configures or scans it",
        ["EVIDGATE_DEV_TOKEN"] = "developer stack token read by scripts, not by any host this test boots",
        ["EVIDGATE_DB_SUPERUSER_PASSWORD"] = "cluster superuser of the dev stack; the test container uses a fixed literal that would match every row",
        ["EVIDGATE_MIGRATOR__CONNECTIONSTRING"] = "read by the migrator process, not by the API host under test",
        ["EVIDGATE_PLATFORM_OPERATOR_PASSWORD"] = "dev-stack role password read by scripts; this world has no such role",
        ["EVIDGATE_S3_ACCESS_KEY"] = "dev-stack object store key read by compose, not by the API host",
        ["EVIDGATE_S3_SECRET_KEY"] = "dev-stack object store key read by compose, not by the API host",
        ["EVIDGATE_SEAWEEDFS_S3_CONFIG"] = "dev-stack object store config file read by the store container",
        ["EVIDGATE_WORKER_SCHED_PASSWORD"] = "scheduler role of the dev stack; this world has no such role login",
    };

    internal static CanaryEnvironment Create(PostgresFixture postgres, TestDatabase database)
    {
        var environment = new CanaryEnvironment();
        environment.AddBase(database);
        environment.AddPeppers();
        environment.AddOperator(database);
        environment.AddProviders();
        environment.AddDatabasePasswords(postgres, database);

        return environment;
    }

    private void AddBase(TestDatabase database)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Configuration["EVIDGATE:Database:ConnectionString"] = database.AppConnectionString;
        Configuration["EVIDGATE:Login:PublicBaseUrl"] = CustomerOrigin;
        Configuration["EVIDGATE:Login:StateLifetimeSeconds"] = "600";
        Configuration["EVIDGATE:Login:RetryAfterSeconds"] = "30";
        Configuration["EVIDGATE:Operator:Origin"] = OperatorOrigin;
        Configuration["EVIDGATE:Operator:ClientId"] = OperatorClientId;
        Configuration["EVIDGATE:Operator:HostedDomain"] = HostedDomain;
        Configuration["EVIDGATE:Operator:Assurance:CheckedBy"] = "owner";
        Configuration["EVIDGATE:Operator:Assurance:CheckedOn"] = today;
        Configuration["EVIDGATE:Operator:Assurance:Evidence"] = "ticket-canary-assurance";
        foreach (var limit in new[] { "LoginLimit", "LinkLimit", "InviteLimit", "CiExchangeLimit", "MagicLinkRequestLimit", "MagicLinkVerifyLimit" })
        {
            Configuration["EVIDGATE:Identity:RateLimits:" + limit] = "1000";
        }
    }

    private void AddPeppers()
    {
        var session = Key("EVIDGATE__SESSION__PEPPER", "session-pepper");
        SessionPepper = Convert.FromBase64String(session.Value);
        Configuration["EVIDGATE:SESSION:PEPPERVERSION"] = "2";
        Key("EVIDGATE__SESSION__PREVIOUSPEPPER", "session-previous-pepper");
        Configuration["EVIDGATE:SESSION:PREVIOUSPEPPERVERSION"] = "1";
        Key("EVIDGATE__CI__SIGNINGKEY", "ci-signing-key");
        Key("EVIDGATE__CI__PEPPER", "ci-pepper");
        Configuration["EVIDGATE:Ci:PepperVersion"] = "2";
        Key("EVIDGATE__CI__PREVIOUSPEPPER", "ci-previous-pepper");
        Configuration["EVIDGATE:Ci:PreviousPepperVersion"] = "1";
        Configuration["EVIDGATE:Ci:Issuer"] = "evidgate-canary";
        Configuration["EVIDGATE:Ci:Audience"] = "evidgate-canary-aud";
        Key("EVIDGATE__INVITE__PEPPER", "invite-pepper");
        Key("EVIDGATE__MAGICLINK__PEPPER", "magiclink-pepper");
        Configuration["EVIDGATE:MagicLink:PepperVersion"] = "1";
    }

    private void AddProviders()
    {
        Cover("EVIDGATE__OIDC__GOOGLE__CLIENTSECRET", Canary.New("env", "google-client-secret"));
        Cover("EVIDGATE__HEALING__LLM__APIKEY", Canary.New("env", "healing-llm-key"));
        Cover("EVIDGATE__NOTIFICATIONS__RESENDAPIKEY", Canary.New("env", "resend-api-key"));
        Key("EVIDGATE__NOTIFICATIONS__SUPPRESSIONPEPPER", "suppression-pepper");
        Cover("EVIDGATE__NOTIFICATIONS__RESENDWEBHOOKSECRET", Canary.Of("env", "resend-webhook-secret", "whsec_" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))));
        Key("EVIDGATE__VIEWER__KEY", "viewer-key");
        Key("EVIDGATE__VIEWER__PREVIOUSKEY", "viewer-previous-key");
        Configuration["EVIDGATE:Viewer:KeyVersion"] = "2";
        Configuration["EVIDGATE:Viewer:PreviousKeyVersion"] = "1";
        Cover("EVIDGATE__TRACKERS__LINEAR__CLIENTSECRET", Canary.New("env", "linear-client-secret"));
        Configuration["EVIDGATE:TRACKERS:LINEAR:ClientId"] = "canary-linear-client";
        Configuration["EVIDGATE:TRACKERS:LINEAR:RedirectUri"] = "https://evidgate.test/v1/tracker-connections/linear/callback";
    }

    private void AddOperator(TestDatabase database)
    {
        var secret = Canary.New("env", "operator-client-secret");
        Cover("EVIDGATE__OPERATOR__CLIENTSECRET", secret);

        var auth = Canary.New("env", "operator-auth-db-password");
        var data = Canary.New("env", "operator-data-db-password");
        OperatorAuthPassword = auth.Value;
        OperatorDataPassword = data.Value;
        Canaries.Add(auth);
        Canaries.Add(data);
        Configuration["EVIDGATE:OPERATOR:CONNECTIONSTRING"] = WithRole(database, "evidgate_operator_auth", auth.Value);
        Configuration["EVIDGATE:OPERATOR:DATACONNECTIONSTRING"] = WithRole(database, "evidgate_operator", data.Value);
        Covered["EVIDGATE__OPERATOR__CONNECTIONSTRING"] = auth;
        Covered["EVIDGATE__OPERATOR__DATACONNECTIONSTRING"] = data;
        Covered["EVIDGATE_OPERATOR_AUTH_PASSWORD"] = auth;
        Covered["EVIDGATE_OPERATOR_PASSWORD"] = data;
    }

    private void AddDatabasePasswords(PostgresFixture postgres, TestDatabase database)
    {
        var app = new NpgsqlConnectionStringBuilder(database.AppConnectionString).Password!;
        var owner = new NpgsqlConnectionStringBuilder(postgres.OwnerConnectionString(database.Name)).Password!;
        var worker = new NpgsqlConnectionStringBuilder(database.WorkerConnectionString).Password!;
        Track("EVIDGATE__DATABASE__CONNECTIONSTRING", Canary.Of("env", "app-db-password", app));
        Covered["EVIDGATE_APP_PASSWORD"] = Covered["EVIDGATE__DATABASE__CONNECTIONSTRING"];
        Canaries.Add(Canary.Of("env", "owner-db-password", owner));
        Canaries.Add(Canary.Of("env", "worker-db-password", worker));
    }

    private Canary Key(string inventoryName, string label)
    {
        var canary = Canary.Key("env", label);
        Cover(inventoryName, canary);

        return canary;
    }

    private void Cover(string inventoryName, Canary canary)
    {
        Configuration[SecretNames.ToConfigurationKey(inventoryName)] = canary.Value;
        Track(inventoryName, canary);
    }

    private void Track(string inventoryName, Canary canary)
    {
        Canaries.Add(canary);
        Covered[inventoryName] = canary;
    }

    private static string WithRole(TestDatabase database, string role, string password) =>
        new NpgsqlConnectionStringBuilder(database.AppConnectionString) { Username = role, Password = password }.ConnectionString;
}
