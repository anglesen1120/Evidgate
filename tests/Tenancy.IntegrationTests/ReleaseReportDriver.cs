using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One stored report as the detail route returned it.</summary>
/// <param name="ReportId">The report.</param>
/// <param name="JobId">The job that built it.</param>
/// <param name="Detail">The detail body.</param>
/// <param name="Payload">The stored snapshot payload.</param>
internal sealed record BuiltReport(Guid ReportId, Guid JobId, JsonElement Detail, JsonElement Payload)
{
    /// <summary>The stored content hash.</summary>
    internal string ContentHash => Detail.GetProperty("content_hash").GetString()!;

    /// <summary>The <c>data</c> of one section.</summary>
    internal JsonElement Section(string sectionId) => ManualOutcomeTestData.Section(Payload, sectionId);

    /// <summary>The automated results section.</summary>
    internal JsonElement AutomatedResults => Section(ReportSectionIds.AutomatedResults);
}

/// <summary>
/// Drives the real release report path: create through the route, read the queued task from the outbox and run the real
/// build job in a tenant scope. The host registers the job and the release source reader the way the Worker composes them.
/// </summary>
internal static class ReleaseReportDriver
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>The sections of a full release report.</summary>
    internal static readonly string[] AllSections =
    [
        ReportSectionIds.TestPlan,
        ReportSectionIds.TestCases,
        ReportSectionIds.Traceability,
        ReportSectionIds.Execution,
        ReportSectionIds.AutomatedResults,
    ];

    /// <summary>The automated results section alone.</summary>
    internal static readonly string[] AutomatedSections = [ReportSectionIds.AutomatedResults];

    /// <summary>The execution section (it carries the release decision) and the automated results section.</summary>
    internal static readonly string[] ExecutionAndAutomatedSections = [ReportSectionIds.Execution, ReportSectionIds.AutomatedResults];

    /// <summary>A world whose host also composes the report build job and the release source reader.</summary>
    internal static Task<ManualRunWorld> StartAsync(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        ManualRunWorld.StartAsync(fixture, hosts, services: services =>
        {
            services.TryAddScoped<TestReportBuildJob>();
        });

    /// <summary>POST one create body to the project's report route.</summary>
    internal static Task<ApiAnswer> CreateAsync(
        ManualRunWorld world,
        object body,
        Action<HttpRequestHeaders>? caller = null,
        Guid? project = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ReportPath(project ?? world.Project),
            caller ?? world.As(world.Admin),
            body,
            NewKey());

    /// <summary>POST a release-scoped create body.</summary>
    internal static Task<ApiAnswer> CreateReleaseAsync(
        ManualRunWorld world,
        IReadOnlyList<Guid> releaseIds,
        string[]? sections = null,
        Action<HttpRequestHeaders>? caller = null,
        Guid? project = null) =>
        CreateAsync(
            world,
            new
            {
                scope_kind = ReportScopeKinds.Release,
                selected_ids = releaseIds,
                sections = sections ?? AutomatedSections,
                language = "en",
            },
            caller,
            project);

    /// <summary>The queued task payload of one job, read back from its outbox row.</summary>
    internal static async Task<ReportJobPayload> PayloadAsync(ManualRunWorld world, Guid jobId, Guid? project = null)
    {
        var key = TestReportTasks.OutboxKey(project ?? world.Project, jobId);
        var json = await world.ScalarAsync<string>(
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' and idempotency_key = '{key}'");

        return JsonSerializer.Deserialize<ReportJobPayload>(json, Wire)!;
    }

    /// <summary>Runs one attempt of the real build job in a tenant scope and commits it.</summary>
    internal static async Task RunJobAsync(ManualRunWorld world, ReportJobPayload payload)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var services = world.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(payload.OrgId, payload.ProjectId, false, cancellationToken);
        await ActivatorUtilities.CreateInstance<TestReportBuildJob>(services.ServiceProvider)
            .RunAsync(payload, cancellationToken);
        await scope.CommitAsync(cancellationToken);
    }

    /// <summary>Runs the job of a created report and returns its published report id.</summary>
    internal static async Task<Guid> RunQueuedAsync(ManualRunWorld world, Guid jobId)
    {
        await RunJobAsync(world, await PayloadAsync(world, jobId));

        return await world.ScalarAsync<Guid>($"select id from public.test_report where org_id = '{world.Org:D}' and job_id = '{jobId:D}'");
    }

    /// <summary>Creates a release report through the route, builds it and returns the stored detail.</summary>
    internal static async Task<BuiltReport> BuildAsync(
        ManualRunWorld world,
        Guid release,
        string[]? sections = null,
        Guid? project = null)
    {
        var created = await CreateReleaseAsync(world, [release], sections, project: project);
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
        var jobId = created.Id("job_id");
        var reportId = await RunQueuedAsync(world, jobId);

        return await GetAsync(world, reportId, project);
    }

    /// <summary>GET one report of the project as the admin and assert 200.</summary>
    internal static async Task<BuiltReport> GetAsync(ManualRunWorld world, Guid reportId, Guid? project = null)
    {
        var answer = await GetDetailAsync(world, reportId, project);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);

        return new BuiltReport(reportId, answer.Id("job_id"), answer.Body.Clone(), answer.Body.GetProperty("payload").Clone());
    }

    /// <summary>GET one report detail, whatever the status.</summary>
    internal static Task<ApiAnswer> GetDetailAsync(ManualRunWorld world, Guid reportId, Guid? project = null) =>
        world.Client.SendAsync(
            HttpMethod.Get,
            ReportPath(project ?? world.Project, $"/{reportId:D}"),
            world.As(world.Admin));

    /// <summary>GET one rendered report download as the admin.</summary>
    internal static Task<HttpResponseMessage> DownloadAsync(
        ManualRunWorld world,
        Guid reportId,
        string format,
        Guid? project = null,
        Action<HttpRequestHeaders>? caller = null)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Get,
            ReportPath(project ?? world.Project, $"/{reportId:D}/download") + "?format=" + format);
        (caller ?? world.As(world.Admin))(request.Headers);
        request.Headers.Add("X-Request-Id", "11111111-1111-4111-8111-111111111111");

        return world.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>The bytes of one download format, asserted 200.</summary>
    internal static async Task<byte[]> DownloadBytesAsync(ManualRunWorld world, Guid reportId, string format)
    {
        using var response = await DownloadAsync(world, reportId, format);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The queued report build tasks of the organization.</summary>
    internal static Task<long> QueuedCountAsync(ManualRunWorld world) =>
        world.ScalarAsync<long>(
            $"select count(*) from public.outbox where org_id = '{world.Org:D}' and task_type = '{TestReportTasks.TaskType}'");

    /// <summary>The report route of a project.</summary>
    internal static string ReportPath(Guid project, string tail = "") =>
        $"/v1/projects/{project:D}/authoring/reports{tail}";
}
