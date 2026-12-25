using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One organization with two projects, a suite with two revisions, staging with two revisions, a production
/// environment and a foreign tenant — all seeded as the owner or superuser — plus the host whose transactions run
/// the job-document writer and reader.
/// </summary>
internal sealed class JobSpecTestWorld : IAsyncDisposable
{
    private readonly PostgresTenancyFixture _fixture;

    private JobSpecTestWorld(
        PostgresTenancyFixture fixture,
        string database,
        TenancyApiFactory api,
        Guid org,
        Guid project,
        Guid siblingProject,
        Guid suiteRevision,
        Guid otherSuiteRevision,
        Guid siblingSuiteRevision,
        Guid environmentRevision,
        Guid nextEnvironmentRevision,
        Guid productionEnvironmentRevision,
        Guid foreignOrg,
        Guid foreignProject,
        Guid foreignSuiteRevision,
        Guid foreignEnvironmentRevision)
    {
        _fixture = fixture;
        Database = database;
        Api = api;
        Org = org;
        Project = project;
        SiblingProject = siblingProject;
        SuiteRevision = suiteRevision;
        OtherSuiteRevision = otherSuiteRevision;
        SiblingSuiteRevision = siblingSuiteRevision;
        EnvironmentRevision = environmentRevision;
        NextEnvironmentRevision = nextEnvironmentRevision;
        ProductionEnvironmentRevision = productionEnvironmentRevision;
        ForeignOrg = foreignOrg;
        ForeignProject = foreignProject;
        ForeignSuiteRevision = foreignSuiteRevision;
        ForeignEnvironmentRevision = foreignEnvironmentRevision;
    }

    internal string Database { get; }

    internal TenancyApiFactory Api { get; }

    internal Guid Org { get; }

    internal Guid Project { get; }

    internal Guid SiblingProject { get; }

    internal Guid SuiteRevision { get; }

    internal Guid OtherSuiteRevision { get; }

    internal Guid SiblingSuiteRevision { get; }

    internal Guid EnvironmentRevision { get; }

    internal Guid NextEnvironmentRevision { get; }

    internal Guid ProductionEnvironmentRevision { get; }

    internal Guid ForeignOrg { get; }

    internal Guid ForeignProject { get; }

    internal Guid ForeignSuiteRevision { get; }

    internal Guid ForeignEnvironmentRevision { get; }

    internal static async Task<JobSpecTestWorld> StartAsync(
        PostgresTenancyFixture fixture,
        TenancyHostPool hosts,
        Action<IServiceCollection>? services = null,
        string? database = null)
    {
        database ??= await fixture.SharedDatabaseAsync();
        var api = hosts.RealResolver(database, configuration: null, services);
        try
        {
            var org = Guid.CreateVersion7();
            var project = Guid.CreateVersion7();
            var siblingProject = Guid.CreateVersion7();
            var main = await SeedMainAsync(fixture, database, org, project, siblingProject);

            var foreignOrg = Guid.CreateVersion7();
            var foreignProject = Guid.CreateVersion7();
            var foreign = await SeedForeignAsync(fixture, database, foreignOrg, foreignProject);

            return new JobSpecTestWorld(
                fixture,
                database,
                api,
                org,
                project,
                siblingProject,
                main.SuiteRevision,
                main.OtherSuiteRevision,
                main.SiblingSuiteRevision,
                main.EnvironmentRevision,
                main.NextEnvironmentRevision,
                main.ProductionEnvironmentRevision,
                foreignOrg,
                foreignProject,
                foreign.SuiteRevision,
                foreign.EnvironmentRevision);
        }
        catch
        {
            await api.DisposeAsync();
            throw;
        }
    }

    /// <summary>Writes one document in its own tenant transaction and commits on success; a refusal commits nothing.</summary>
    internal async Task<Result<string>> WriteAsync(Guid runId, JobSpec spec, Guid? orgId = null)
    {
        await using var scope = await ContractScope.BeginAsync(Api, orgId ?? Org);
        var result = await scope.Resolve<IJobSpecWriter>().WriteAsync(runId, spec, TestContext.Current.CancellationToken);
        if (result.IsSuccess)
        {
            await scope.CommitAsync();
        }

        return result;
    }

    /// <summary>Reads one document in its own read-only tenant transaction.</summary>
    internal async Task<Result<StoredJobSpec>> ReadAsync(string jobSpecHash, Guid? orgId = null)
    {
        await using var scope = await ContractScope.BeginAsync(Api, orgId ?? Org, readOnly: true);
        return await scope.Resolve<IJobSpecReader>().ReadAsync(jobSpecHash, TestContext.Current.CancellationToken);
    }

    /// <summary>Seeds one manifest and its run for the main organization's project.</summary>
    internal Task<Guid> SeedRunAsync(
        Guid suiteRevisionId,
        Guid environmentRevisionId,
        string? testCommit = null,
        string? componentsJson = null) =>
        SeedRunAsync(Org, Project, suiteRevisionId, environmentRevisionId, testCommit, componentsJson);

    /// <summary>
    /// Seeds one manifest and its run as the superuser with triggers skipped, so no state event, audit row or
    /// outbox row exists: the run carries exactly what <c>job_spec_run_fk</c> and the pin checks read.
    /// </summary>
    internal async Task<Guid> SeedRunAsync(
        Guid orgId,
        Guid projectId,
        Guid suiteRevisionId,
        Guid environmentRevisionId,
        string? testCommit = null,
        string? componentsJson = null)
    {
        var manifestId = Guid.CreateVersion7();
        var runId = Guid.CreateVersion7();
        var manifestHash = "sha256:" + manifestId.ToString("N") + manifestId.ToString("N");
        componentsJson ??= JobSpecSamples.DefaultComponents;
        var token = TestContext.Current.CancellationToken;

        await using var connection = await _fixture.OpenSuperuserAsync(Database);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using (var triggers = connection.CreateCommand())
        {
            triggers.Transaction = transaction;
            triggers.CommandText = "set local session_replication_role = replica";
            await triggers.ExecuteNonQueryAsync(token);
        }

        await ExecuteAsync(
            connection,
            transaction,
            """
            insert into public.manifest
                (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id,
                 shard_plan, matrix, env_needs, planned_count, document, verified_by)
            values (@id, @org_id, @project_id, @manifest_hash, 1, @suite_revision_id, @environment_revision_id,
                    '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, 0, '{}'::jsonb, 'probe')
            """,
            ("id", manifestId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manifest_hash", manifestHash),
            ("suite_revision_id", suiteRevisionId),
            ("environment_revision_id", environmentRevisionId));
        await ExecuteAsync(
            connection,
            transaction,
            """
            insert into public.run
                (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id, test_commit,
                 components, collection_deadline_at, late_window_minutes)
            values (@id, @org_id, @project_id, @manifest_id, @suite_revision_id, @environment_revision_id,
                    @test_commit, @components::jsonb, now() + interval '2 hours', 1440)
            """,
            ("id", runId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manifest_id", manifestId),
            ("suite_revision_id", suiteRevisionId),
            ("environment_revision_id", environmentRevisionId),
            ("test_commit", (object?)testCommit ?? DBNull.Value),
            ("components", componentsJson));
        await transaction.CommitAsync(token);

        return runId;
    }

    /// <summary>Counts the organization's stored job documents as the superuser.</summary>
    internal Task<long> CountAsync(Guid? orgId = null) =>
        _fixture.ScalarAsync<long>(Database, $"select count(*) from public.job_spec where org_id = '{(orgId ?? Org):D}'");

    internal async Task<Guid> JobSpecIdAsync(string jobSpecHash)
    {
        var id = await _fixture.ScalarAsync<string>(
            Database,
            $"select id::text from public.job_spec where org_id = '{Org:D}' and job_spec_hash = '{jobSpecHash}'");
        return Guid.Parse(id);
    }

    internal Task<string> StoredSpecTextAsync(string jobSpecHash) =>
        _fixture.ScalarAsync<string>(
            Database,
            $"select spec::text from public.job_spec where org_id = '{Org:D}' and job_spec_hash = '{jobSpecHash}'");

    internal Task<bool> RunExistsAsync(Guid runId) =>
        _fixture.ScalarAsync<bool>(Database, $"select exists (select 1 from public.run where id = '{runId:D}')");

    /// <summary>
    /// Changes one stored row as the owner with the immutability trigger disabled, the only way a committed
    /// document can change, and re-enables the trigger before committing; a failing update rolls both back.
    /// </summary>
    internal async Task MutateOwnerAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(Database), Org);
        await owner.ExecuteAsync("alter table public.job_spec disable trigger job_spec_immutable");
        await owner.ExecuteAsync(sql, parameters);
        await owner.ExecuteAsync("alter table public.job_spec enable trigger job_spec_immutable");
        await owner.CommitAsync();
    }

    public async ValueTask DisposeAsync() => await Api.DisposeAsync();

    private static async Task<MainIds> SeedMainAsync(
        PostgresTenancyFixture fixture,
        string database,
        Guid org,
        Guid project,
        Guid siblingProject)
    {
        var suite = Guid.CreateVersion7();
        var suiteRevision = Guid.CreateVersion7();
        var otherSuiteRevision = Guid.CreateVersion7();
        var siblingSuite = Guid.CreateVersion7();
        var siblingSuiteRevision = Guid.CreateVersion7();
        var staging = Guid.CreateVersion7();
        var production = Guid.CreateVersion7();
        var environmentRevision = Guid.CreateVersion7();
        var nextEnvironmentRevision = Guid.CreateVersion7();
        var productionEnvironmentRevision = Guid.CreateVersion7();

        await using var seed = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database), org);
        await InsertTenantAsync(seed, org, project, "Checkout", "checkout");
        await seed.ExecuteAsync(
            "insert into public.project (id, org_id, name, slug) values (@id, @org_id, 'Store', 'store')",
            ("id", siblingProject),
            ("org_id", org));
        await seed.ExecuteAsync(
            "insert into public.suite (id, org_id, project_id, name, slug) values (@id, @org_id, @project_id, 'Core', 'core')",
            ("id", suite),
            ("org_id", org),
            ("project_id", project));
        await seed.ExecuteAsync(
            "insert into public.suite (id, org_id, project_id, name, slug) values (@id, @org_id, @project_id, 'Sibling', 'sibling')",
            ("id", siblingSuite),
            ("org_id", org),
            ("project_id", siblingProject));
        await InsertSuiteRevisionAsync(seed, org, suite, suiteRevision, revisionNo: 1, letter: 'a');
        await InsertSuiteRevisionAsync(seed, org, suite, otherSuiteRevision, revisionNo: 2, letter: 'b');
        await InsertSuiteRevisionAsync(seed, org, siblingSuite, siblingSuiteRevision, revisionNo: 1, letter: 'c');
        await seed.ExecuteAsync(
            "insert into public.environment (id, org_id, project_id, environment_key, name) values (@id, @org_id, @project_id, 'staging', 'Staging')",
            ("id", staging),
            ("org_id", org),
            ("project_id", project));
        await seed.ExecuteAsync(
            "insert into public.environment (id, org_id, project_id, environment_key, name) values (@id, @org_id, @project_id, 'production', 'Production')",
            ("id", production),
            ("org_id", org),
            ("project_id", project));
        await InsertEnvironmentRevisionAsync(
            seed, org, project, staging, environmentRevision, revisionNo: 1, letter: 'd', ["secret:API_TOKEN", "secret:DB_PASSWORD"]);
        await InsertEnvironmentRevisionAsync(
            seed, org, project, staging, nextEnvironmentRevision, revisionNo: 2, letter: 'e', ["secret:API_TOKEN"]);
        await InsertEnvironmentRevisionAsync(
            seed, org, project, production, productionEnvironmentRevision, revisionNo: 1, letter: 'f', ["secret:ONLY_PROD"]);
        await seed.CommitAsync();

        return new MainIds(
            suiteRevision,
            otherSuiteRevision,
            siblingSuiteRevision,
            environmentRevision,
            nextEnvironmentRevision,
            productionEnvironmentRevision);
    }

    private static async Task<(Guid SuiteRevision, Guid EnvironmentRevision)> SeedForeignAsync(
        PostgresTenancyFixture fixture,
        string database,
        Guid org,
        Guid project)
    {
        var suite = Guid.CreateVersion7();
        var suiteRevision = Guid.CreateVersion7();
        var environment = Guid.CreateVersion7();
        var environmentRevision = Guid.CreateVersion7();

        await using var seed = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database), org);
        await InsertTenantAsync(seed, org, project, "Foreign", "foreign");
        await seed.ExecuteAsync(
            "insert into public.suite (id, org_id, project_id, name, slug) values (@id, @org_id, @project_id, 'Foreign', 'foreign')",
            ("id", suite),
            ("org_id", org),
            ("project_id", project));
        await InsertSuiteRevisionAsync(seed, org, suite, suiteRevision, revisionNo: 1, letter: '7');
        await seed.ExecuteAsync(
            "insert into public.environment (id, org_id, project_id, environment_key, name) values (@id, @org_id, @project_id, 'staging', 'Staging')",
            ("id", environment),
            ("org_id", org),
            ("project_id", project));
        await InsertEnvironmentRevisionAsync(
            seed, org, project, environment, environmentRevision, revisionNo: 1, letter: '8', ["secret:FOREIGN_TOKEN"]);
        await seed.CommitAsync();

        return (suiteRevision, environmentRevision);
    }

    private static async Task InsertTenantAsync(TenantScope seed, Guid org, Guid project, string name, string slugPrefix)
    {
        await seed.ExecuteAsync(
            "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org),
            ("name", name),
            ("slug", $"{slugPrefix}-{org:N}"[..37]));
        await seed.ExecuteAsync(
            "insert into public.project (id, org_id, name, slug) values (@id, @org_id, 'Checkout', 'checkout')",
            ("id", project),
            ("org_id", org));
    }

    private static Task<int> InsertSuiteRevisionAsync(
        TenantScope seed,
        Guid org,
        Guid suite,
        Guid revision,
        int revisionNo,
        char letter) =>
        seed.ExecuteAsync(
            """
            insert into public.suite_revision
                (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
            values (@id, @org_id, @suite_id, @revision_no, @hash, '{"kind":"none"}'::jsonb, '{"max_retries":0}'::jsonb)
            """,
            ("id", revision),
            ("org_id", org),
            ("suite_id", suite),
            ("revision_no", revisionNo),
            ("hash", "sha256:" + new string(letter, 64)));

    private static Task<int> InsertEnvironmentRevisionAsync(
        TenantScope seed,
        Guid org,
        Guid project,
        Guid environment,
        Guid revision,
        int revisionNo,
        char letter,
        string[] secretRefs) =>
        seed.ExecuteAsync(
            """
            insert into public.environment_revision
                (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, secret_refs,
                 revision_hash, created_by)
            values (@id, @org_id, @project_id, @environment_id, @revision_no, '{}'::jsonb, '{}'::jsonb, @secret_refs,
                    @hash, 'probe')
            """,
            ("id", revision),
            ("org_id", org),
            ("project_id", project),
            ("environment_id", environment),
            ("revision_no", revisionNo),
            ("secret_refs", secretRefs),
            ("hash", "sha256:" + new string(letter, 64)));

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private sealed record MainIds(
        Guid SuiteRevision,
        Guid OtherSuiteRevision,
        Guid SiblingSuiteRevision,
        Guid EnvironmentRevision,
        Guid NextEnvironmentRevision,
        Guid ProductionEnvironmentRevision);
}
