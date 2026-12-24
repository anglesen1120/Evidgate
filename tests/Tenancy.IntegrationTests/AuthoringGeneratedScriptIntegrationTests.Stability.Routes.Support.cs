using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    /// <summary>Distinctive canaries seeded into script content, case title, step text, locator name and file name.</summary>
    internal const string LeakTitle = "TITLE-CANARY-7f3a9c";
    internal const string LeakStep = "STEP-CANARY-4b8d1e";
    internal const string LeakLocator = "LOCATOR-CANARY-9c2f7a";
    internal const string LeakFile = "FILE-CANARY-5e6a0d.spec.ts";

    internal static string LeakStepsJson =>
        $$"""{"steps":[{"no":1,"action":"{{LeakStep}}","expected":"Shown"},{"no":2,"action":"Click pay","expected":"Paid"}]}""";

    private static string StabilityUrl(World world, Guid scriptId, string route) =>
        $"{world.Scripts}/{scriptId:D}/{route}";

    private static Task<ApiAnswer> StabilityCheckAsync(
        World world,
        Guid scriptId,
        string? key = null,
        Action<HttpRequestHeaders>? caller = null,
        object? body = null) =>
        PostStabilityAsync(world, scriptId, "stability-check", body ?? new { }, key ?? NewKey(), caller: caller);

    private static Task<ApiAnswer> ActivateScriptAsync(
        World world,
        Guid scriptId,
        string? ifMatch = "\"1\"",
        string? key = null,
        Action<HttpRequestHeaders>? caller = null,
        object? body = null) =>
        PostStabilityAsync(world, scriptId, "activate", body ?? new { }, key ?? NewKey(), ifMatch, caller);

    private static Task<ApiAnswer> RetireScriptRequestAsync(
        World world,
        Guid scriptId,
        object? body = null,
        string? key = null,
        Action<HttpRequestHeaders>? caller = null) =>
        PostStabilityAsync(
            world, scriptId, "retire", body ?? new { reason = "superseded" }, key ?? NewKey(), caller: caller);

    private static Task<ApiAnswer> PostStabilityAsync(
        World world,
        Guid scriptId,
        string route,
        object body,
        string? key,
        string? ifMatch = null,
        Action<HttpRequestHeaders>? caller = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            StabilityUrl(world, scriptId, route),
            caller ?? world.As,
            body,
            key,
            ifMatch);

    private static void AssertInsufficient(ApiAnswer answer, string reason, int actual)
    {
        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("stability_insufficient");
        var detail = answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .Single(entry => entry.GetProperty("path").GetString() == "/stability");
        detail.GetProperty("reason").GetString().ShouldBe(reason);
        detail.GetProperty("limit").GetInt64().ShouldBe(3);
        detail.GetProperty("actual").GetInt64().ShouldBe(actual);
    }

    internal async Task<Guid[]> QueueRunsAsync(
        World world,
        StabilityScript script,
        StabilityFactsReader reader,
        int count,
        bool green = true,
        string componentsJson = """{"web":"1.0"}""",
        string origin = "ci",
        int startMinute = 5)
    {
        var finish = script.ApprovedAt.AddMinutes(startMinute);
        var runs = new Guid[count];
        for (var i = 0; i < count; i++)
        {
            runs[i] = await QueueRunAsync(
                world,
                script,
                reader,
                finishedAt: finish.AddMinutes(i),
                origin: origin,
                componentsJson: componentsJson,
                passedFirst: green ? 1 : 0);
        }

        return runs;
    }

    internal async Task<string> AuditRowsTextAsync(World world, params string[] actions)
    {
        var list = string.Join(",", actions.Select(action => "'" + action + "'"));
        var rows = await _fixture.ColumnAsync<string>(
            world.Database,
            $"select to_jsonb(a)::text from public.audit_log a where org_id = '{world.Org:D}' and action in ({list})");
        return string.Join("\n", rows);
    }

    private static string ErrorBodyText(ApiAnswer answer) => answer.Body.GetRawText();

    private static string SingleDetailReason(ApiAnswer answer) =>
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .Single().GetProperty("reason").GetString()!;
}
