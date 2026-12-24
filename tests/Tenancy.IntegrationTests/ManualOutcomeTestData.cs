using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Reports;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Shared steps of the manual outcome suites: requirements and links seeded by SQL, runs and results through the routes,
/// and a report built by the real job so the numbers are the published ones.
/// </summary>
internal static class ManualOutcomeTestData
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Seeds a requirement with one version and one link to the given live item or manual case.</summary>
    internal static async Task<Guid> AddRequirementAsync(ManualRunWorld world, string title, Guid? item = null, Guid? manualCase = null)
    {
        (item.HasValue ^ manualCase.HasValue).ShouldBeTrue("a link names exactly one target");
        var requirement = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var column = item.HasValue ? "checklist_item_id" : "manual_test_case_id";
        var target = item ?? manualCase!.Value;
        await world.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"""
            insert into public.requirement (id, org_id, project_id, kind, title, head_version_no)
            values ('{requirement:D}', '{world.Org:D}', '{world.Project:D}', 'user_story', '{title}', 1);
            insert into public.requirement_version (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values ('{version:D}', '{world.Org:D}', '{world.Project:D}', '{requirement:D}', 1, 'Requirement body', 'sha256:' || repeat('b', 64), 'manual');
            insert into public.requirement_link (id, org_id, project_id, requirement_id, requirement_version_id, {column})
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{requirement:D}', '{version:D}', '{target:D}');
            """));
        return requirement;
    }

    /// <summary>Creates a run through the route and maps each selected manual case to its run case.</summary>
    internal static async Task<(Guid RunId, Dictionary<Guid, Guid> RunCases)> CreateRunAsync(ManualRunWorld world, string name, params Guid[] caseIds)
    {
        var created = await world.CreateRunAsync(new
        {
            name,
            build_label = "build-outcome",
            selection = new { case_ids = caseIds },
        });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

        return (
            created.Id("run_id"),
            created.Body.GetProperty("cases").EnumerateArray().ToDictionary(
                item => item.GetProperty("manual_test_case_id").GetGuid(),
                item => item.GetProperty("run_case_id").GetGuid()));
    }

    internal static Task<ApiAnswer> AppendAsync(ManualRunWorld world, Guid runId, Guid runCaseId, string status) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            ManualRunWorld.RunPath(runId) + "/results",
            world.As(world.Admin),
            new { run_case_id = runCaseId, status },
            NewKey());

    internal static Task<ApiAnswer> SummaryAsync(ManualRunWorld world, Guid runId, Action<HttpRequestHeaders>? caller = null) =>
        world.Client.SendAsync(HttpMethod.Get, ManualRunWorld.RunPath(runId) + "/summary", caller ?? world.As(world.Admin));

    internal static Task<ApiAnswer> CoverageAsync(ManualRunWorld world, Guid requirement) =>
        world.Client.SendAsync(
            HttpMethod.Get,
            string.Create(CultureInfo.InvariantCulture, $"/v1/projects/{world.Project:D}/authoring/requirements/{requirement:D}/coverage"),
            world.As(world.Admin));

    internal static Task<ApiAnswer> ReportCreateAsync(
        ManualRunWorld world, string scopeKind, Guid[] ids, string[] sections, Guid? project = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            string.Create(CultureInfo.InvariantCulture, $"/v1/projects/{(project ?? world.Project):D}/authoring/reports"),
            world.As(world.Admin),
            new { scope_kind = scopeKind, selected_ids = ids, sections, language = "en" },
            NewKey());

    /// <summary>Creates a report through the route, runs the real build job and returns the stored payload.</summary>
    internal static async Task<JsonElement> BuildReportAsync(
        ManualRunWorld world, string scopeKind, Guid[] ids, string[] sections)
    {
        var created = await ReportCreateAsync(world, scopeKind, ids, sections);
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
        var jobId = created.Id("job_id");
        await RunJobAsync(world, await QueuedAsync(world, jobId));
        var reportId = await world.ScalarAsync<Guid>(
            $"select id from public.test_report where job_id = '{jobId:D}'");
        var detail = await world.Client.SendAsync(
            HttpMethod.Get,
            string.Create(CultureInfo.InvariantCulture, $"/v1/projects/{world.Project:D}/authoring/reports/{reportId:D}"),
            world.As(world.Admin));
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);

        return detail.Body.GetProperty("payload").Clone();
    }

    internal static JsonElement Section(JsonElement payload, string sectionId) =>
        payload.GetProperty("sections").EnumerateArray()
            .Single(section => section.GetProperty("id").GetString() == sectionId)
            .GetProperty("data").Clone();

    /// <summary>Asserts the counts body of the summary or of the coverage <c>result_counts</c>.</summary>
    internal static void AssertOutcomeCounts(
        JsonElement counts, int total, int passed, int failed, int blocked, int skipped, int notExecuted)
    {
        counts.GetProperty("total").GetInt32().ShouldBe(total);
        counts.GetProperty("passed").GetInt32().ShouldBe(passed);
        counts.GetProperty("failed").GetInt32().ShouldBe(failed);
        counts.GetProperty("blocked").GetInt32().ShouldBe(blocked);
        counts.GetProperty("skipped").GetInt32().ShouldBe(skipped);
        counts.GetProperty("not_executed").GetInt32().ShouldBe(notExecuted);
    }

    /// <summary>Asserts the execution section's manual block; <paramref name="total"/> null means no result at all was recorded.</summary>
    internal static void AssertReportCounts(
        JsonElement execution, int total, int passed, int failed, int blocked, int skipped, int notExecuted)
    {
        var manual = execution.GetProperty("manual");
        manual.GetProperty("state").GetString().ShouldBe("recorded");
        manual.GetProperty("total_cases").GetInt32().ShouldBe(total);
        var counts = manual.GetProperty("counts").EnumerateArray().ToDictionary(
            row => row.GetProperty("key").GetString()!,
            row => row.GetProperty("count").GetInt32());
        counts["passed"].ShouldBe(passed);
        counts["failed"].ShouldBe(failed);
        counts["blocked"].ShouldBe(blocked);
        counts["skipped"].ShouldBe(skipped);
        counts["not_executed"].ShouldBe(notExecuted);
    }

    /// <summary>The <c>details[0]</c> path and reason of a 422 <c>request_invalid</c>.</summary>
    internal static void Refused(ApiAnswer answer, string path, string reason)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetProperty("error").GetProperty("details")[0].ShouldSatisfyAllConditions(
            detail => detail.GetProperty("path").GetString().ShouldBe(path),
            detail => detail.GetProperty("reason").GetString().ShouldBe(reason));
    }

    private static async Task<ReportJobPayload> QueuedAsync(ManualRunWorld world, Guid jobId)
    {
        var key = TestReportTasks.OutboxKey(world.Project, jobId);
        var json = await world.ScalarAsync<string>(
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' and idempotency_key = '{key}'");

        return JsonSerializer.Deserialize<ReportJobPayload>(json, Wire)!;
    }

    private static async Task RunJobAsync(ManualRunWorld world, ReportJobPayload payload)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var services = world.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(payload.OrgId, payload.ProjectId, false, cancellationToken);
        await ActivatorUtilities.CreateInstance<TestReportBuildJob>(services.ServiceProvider)
            .RunAsync(payload, cancellationToken);
        await scope.CommitAsync(cancellationToken);
    }

    internal static Guid Id(this JsonElement element, string name) => element.GetProperty(name).GetGuid();

    internal static string? Text(this JsonElement element, string name) => element.GetProperty(name).GetString();
}
