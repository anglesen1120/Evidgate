using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Evidgate.Api.OperatorIngress;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// A live support grant opens reads only: every operator write stays refused and changes no row, and one granted
/// read asks the database for the grant exactly once.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpSupportGrantBoundaryTests(DatabaseFixture fixture)
{
    private static readonly string[] NotRefusedUnderGrant =
    [
        "POST /internal/operator/support-grants",
        // Keyed by the caller's own grant id, not grant-gated: a live grant does not refuse it, and a path
        // that is not one of the caller's grants answers 404, not 403.
        "POST /internal/operator/support-grants/{id:guid}/relinquish",
        "POST /internal/operator/session/sign-out",
        "POST /internal/operator/healing/switch",
        "PUT /internal/operator/ai-spend/global-cap",
        "POST /internal/operator/mail/diagnostics",
        // A platform command of any signed-in operator, outside every organization.
        "PUT /internal/operator/plans/{code}",
        // A platform command of any signed-in operator, naming one organization to cut off its agents.
        "POST /internal/operator/orgs/{o:guid}/service-identities/revoke-all",
        // A platform command of any signed-in operator, naming one run of one organization.
        "POST /internal/operator/orgs/{o:guid}/runs/{r:guid}/evaluations",
        // Platform commands on Evidgate's own workers, outside every organization.
        "POST /internal/operator/hosted-workers",
        "POST /internal/operator/hosted-workers/{id:guid}/revoke",
        "POST /internal/operator/hosted-execution/switch",
        // A platform command of any signed-in operator: the switch for self sign-up.
        "POST /internal/operator/sign-up/switch",
        // Checks for a billing grant in its own database function; refused under a read grant by the plan tests.
        "PUT /internal/operator/orgs/{o:guid}/plan-assignment",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithAValidGrant_EveryOperatorWriteIsRefusedAndNoRowChanges()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "writes");
        var project = await SeedProjectAsync(host, org, "writes-project");
        var subject = "op-writes-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        await SeedGrantAsync(host, org, operatorId, [project]);

        var before = await SnapshotAsync(host, org, operatorId);
        var scopesBefore = host.TenantScopes.Opens;
        var checkedWrites = 0;

        foreach (var endpoint in OperatorHttpRoutes.Discover(host))
        {
            var method = OperatorHttpRoutes.MethodOf(endpoint);
            if (method == "GET")
            {
                continue;
            }

            var template = OperatorHttpRoutes.TemplateOf(endpoint);
            if (NotRefusedUnderGrant.Contains($"{method} {template}", StringComparer.Ordinal))
            {
                continue;
            }

            var path = Regex.Replace(template, @"\{[^}]+\}", org.ToString("D"));
            using var response = await SendOperatorAsync(
                client, new HttpMethod(method), path, signed, "{}", Guid.CreateVersion7().ToString("D"));
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {template} under a valid grant");
            (await ErrorCodeAsync(response)).ShouldBe("forbidden", $"{method} {template} under a valid grant");
            await before.ShouldBeUnchangedAsync(host, org, operatorId, $"{method} {template} changed a row");
            checkedWrites++;
        }

        checkedWrites.ShouldBeGreaterThanOrEqualTo(5, "the operator ingress declares several write routes");
        host.TenantScopes.Opens.ShouldBe(scopesBefore, "a refused write opens no tenant transaction");

        // The grant itself still works: the read it covers is admitted, so the refusals came from the write gate.
        using var read = await GetProjectsAsync(client, signed, org);
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GrantedRead_LooksUpTheGrantOnceAndRecordsOneSupportRead()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "lookup");
        var project = await SeedProjectAsync(host, org, "lookup-project");
        var subject = "op-lookup-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        await SeedGrantAsync(host, org, operatorId, [project]);
        var traceId = Guid.CreateVersion7().ToString("N");

        using var commands = new CommandRecorder(traceId);
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/internal/operator/orgs/{org:D}/projects");
        request.Headers.Add("Cookie", signed.CookieHeader);
        request.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId}-00f067aa0ba902b7-01");
        using var response = await client.SendAsync(request, Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));

        commands.UserCommands.ShouldNotBeEmpty("the recorder must observe the request's database commands");
        commands.Count("operator_grant_lookup").ShouldBe(1);
        commands.Count("support_read_record").ShouldBe(1);
    }

    private sealed class RowSnapshot(long grants, long audit, long securityEvents, long projects, long operatorAudit, long sessions)
    {
        public long Grants { get; } = grants;

        public long Audit { get; } = audit;

        public long SecurityEvents { get; } = securityEvents;

        public long Projects { get; } = projects;

        public long OperatorAudit { get; } = operatorAudit;

        public long Sessions { get; } = sessions;

        public async Task ShouldBeUnchangedAsync(OperatorHttpTestHost host, Guid org, Guid operatorId, string because)
        {
            var now = await SnapshotAsync(host, org, operatorId);
            now.Grants.ShouldBe(Grants, because);
            now.Audit.ShouldBe(Audit, because);
            now.SecurityEvents.ShouldBe(SecurityEvents, because);
            now.Projects.ShouldBe(Projects, because);
            now.OperatorAudit.ShouldBe(OperatorAudit, because);
            now.Sessions.ShouldBe(Sessions, because);
        }
    }

    private static async Task<RowSnapshot> SnapshotAsync(OperatorHttpTestHost host, Guid org, Guid operatorId)
    {
        await using var connection = new NpgsqlConnection(host.Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        return new RowSnapshot(
            await ScalarAsync(connection, "select count(*) from public.support_grant where org_id = @org", ("org", org)),
            await ScalarAsync(connection, "select count(*) from public.audit_log where org_id = @org", ("org", org)),
            await ScalarAsync(connection, "select count(*) from public.security_event where org_id = @org", ("org", org)),
            await ScalarAsync(connection, "select count(*) from public.project where org_id = @org", ("org", org)),
            await ScalarAsync(connection, "select count(*) from public.platform_operator_audit where operator_id = @op", ("op", operatorId)),
            await ScalarAsync(
                connection,
                "select count(*) from public.platform_operator_session where operator_id = @op",
                ("op", operatorId)));
    }

    private static async Task<long> ScalarAsync(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    /// <summary>The database commands of one trace, captured from the Npgsql spans the host emits.</summary>
    private sealed class CommandRecorder : IDisposable
    {
        private readonly string _traceId;
        private readonly ActivityListener _listener;
        private readonly List<string> _commands = [];

        public CommandRecorder(string traceId)
        {
            _traceId = traceId;
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name is "Npgsql" or "Microsoft.AspNetCore",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    if (activity.Source.Name != "Npgsql" || activity.TraceId.ToHexString() != _traceId)
                    {
                        return;
                    }

                    var text = activity.DisplayName + " " + string.Join(
                        ' ',
                        activity.TagObjects.Select(tag => tag.Value?.ToString() ?? string.Empty));
                    lock (_commands)
                    {
                        _commands.Add(text);
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public List<string> UserCommands
        {
            get
            {
                lock (_commands)
                {
                    return [.. _commands];
                }
            }
        }

        public int Count(string statement) =>
            UserCommands.Count(command => command.Contains(statement, StringComparison.Ordinal));

        public void Dispose() => _listener.Dispose();
    }
}
