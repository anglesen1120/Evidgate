using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Generation;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGenerationSourcesRequestTests
{
    private sealed record SeededRequirement(Guid RequirementId, Guid VersionId);

    private sealed record SeededBug(Guid Id, string ProviderKey);

    private readonly record struct Refused(string Path, string Reason, string Message);

    private async Task WithWorldAsync(Func<World, HttpClient, Task> body, Action<SpyGateway>? configure = null)
    {
        await using var world = await SeedWorldAsync(configure);
        try
        {
            using var client = world.Api.CreateClient();
            await body(world, client);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private static string GenerationsUrl(World world) => $"/v1/projects/{world.Project:D}/authoring/generations";

    private static Task<ApiAnswer> PostAsync(World world, HttpClient client, object body, string key) =>
        client.SendAsync(HttpMethod.Post, GenerationsUrl(world), As(world), body, key);

    private static Refused Refusal(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        var detail = answer.Body.GetProperty("error").GetProperty("details")[0];
        return new Refused(
            detail.GetProperty("path").GetString()!,
            detail.GetProperty("reason").GetString()!,
            answer.ErrorMessage!);
    }

    private static void ShouldRefuse(ApiAnswer answer, string path, string reason)
    {
        var refusal = Refusal(answer);
        refusal.Path.ShouldBe(path);
        refusal.Reason.ShouldBe(reason);
    }

    private static Dictionary<string, object?> ChecklistBody(
        World world,
        IReadOnlyList<Guid> requirementIds,
        Guid? bugId = null,
        bool withRequirementIds = true)
    {
        var body = new Dictionary<string, object?>
        {
            ["action"] = "checklist",
            ["feature_node_id"] = world.Node,
            ["role_profile_ref"] = new { profile_id = world.Template, version_no = 1, source = "seed" },
        };
        if (withRequirementIds)
        {
            body["requirement_ids"] = requirementIds.ToArray();
        }

        if (bugId is not null)
        {
            body["bug_id"] = bugId;
        }

        return body;
    }

    private static Dictionary<string, object?> BugBody(
        World world,
        Guid template,
        Guid? bugId,
        IReadOnlyList<Guid>? items,
        IReadOnlyList<Guid>? requirementIds = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["action"] = "test_case",
            ["role_profile_ref"] = new { profile_id = template, version_no = 1, source = "seed" },
        };
        if (bugId is not null)
        {
            body["bug_id"] = bugId;
        }

        if (items is not null)
        {
            body["checklist_item_ids"] = items.ToArray();
        }

        if (requirementIds is not null)
        {
            body["requirement_ids"] = requirementIds.ToArray();
        }

        return body;
    }

    private async Task<SeededRequirement> SeedRequirementAsync(
        World world,
        string title,
        string body,
        Guid? project = null,
        Guid? org = null,
        bool deleted = false)
    {
        var requirement = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var orgId = org ?? world.Org;
        var projectId = project ?? world.Project;
        await Fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.requirement (id, org_id, project_id, kind, title, head_version_no, deleted_at)
            values ('{requirement:D}', '{orgId:D}', '{projectId:D}', 'user_story', '{title}', 1, {(deleted ? "now()" : "null")});
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values ('{version:D}', '{orgId:D}', '{projectId:D}', '{requirement:D}', 1, '{body}', '{NewHash()}', 'manual');
            """);
        return new SeededRequirement(requirement, version);
    }

    // Appends a new head version through the same shape the requirement writer uses.
    private async Task AppendRequirementVersionAsync(World world, Guid requirement, string body)
    {
        await Fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            select gen_random_uuid(), r.org_id, r.project_id, r.id, r.head_version_no + 1, '{body}', '{NewHash()}', 'manual'
              from public.requirement r
             where r.id = '{requirement:D}';
            update public.requirement set head_version_no = head_version_no + 1 where id = '{requirement:D}';
            """);
    }

    private async Task<(Guid Org, Guid Project)> SeedForeignProjectAsync(World world)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.organization (id, name, slug) values ('{org:D}', 'Foreign', '{Unique.Slug("foreign")}');
            insert into public.project (id, org_id, name, slug) values ('{project:D}', '{org:D}', 'F', '{Unique.Slug("foreign-project")}');
            """);
        return (org, project);
    }

    private async Task<SeededBug> SeedBugAsync(
        World world,
        string? title,
        string kind = "bug",
        bool removed = false,
        Guid? project = null,
        Guid? org = null,
        string? providerKey = null)
    {
        var orgId = org ?? world.Org;
        var projectId = project ?? world.Project;
        var connection = Guid.CreateVersion7();
        var bug = Guid.CreateVersion7();
        var key = providerKey ?? "BUG-" + bug.ToString("N", CultureInfo.InvariantCulture)[..8];
        var titleSql = title is null ? "null" : $"'{title}'";
        await Fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher)
            select '{connection:D}', '{orgId:D}', '{projectId:D}', 'linear', 'probe-cipher'
             where not exists (select 1 from public.tracker_connection where org_id = '{orgId:D}' and project_id = '{projectId:D}');
            insert into public.tracker_item
                (id, org_id, project_id, connection_id, provider_id, provider_key, kind, title, removed_at, content_hash)
            select '{bug:D}', '{orgId:D}', '{projectId:D}', c.id, 'p-{bug:N}', '{key}', '{kind}',
                   {titleSql}, {(removed ? "now()" : "null")}, '{NewHash()}'
              from public.tracker_connection c
             where c.org_id = '{orgId:D}' and c.project_id = '{projectId:D}';
            """);
        return new SeededBug(bug, key);
    }

    private Task<string> TextAsync(World world, string sql) => Fixture.ScalarAsync<string>(world.Database, sql);

    private Task<string> ErrorCodeAsync(World world, Guid generationId) =>
        Fixture.ScalarAsync<string>(
            world.Database,
            $"select coalesce(error ->> 'code', '') from public.authoring_generation where id = '{generationId:D}'");

    /// <summary>
    /// A world whose caller holds authoring:generate but not authoring:read, the shape a generate-only role has;
    /// every other permission is granted so the route itself is reachable.
    /// </summary>
    private async Task<World> SeedNoReadWorldAsync()
    {
        var database = await Fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var intake = Guid.CreateVersion7();
        var template = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        const string text = "Checkout requires the total to match the cart.";
        string profileHash;
        using (var document = JsonDocument.Parse(ProfileJson))
        {
            profileHash = RoleProfileDocument.Parse(document.RootElement, "/content").Document!.ContentHash(false);
        }

        await SeedRowsAsync(database, org, project, node, intake, template, user, membership, text, profileHash);

        var spy = new SpyGateway();
        spy.PersistCall = call => Fixture.ExecuteAsync(
            database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
                values ('{call.CallId!.Value:D}', '{org:D}', '{project:D}', 'authoring_generation', '{call.Model}', '{call.PromptVersion}', 'ok');
                """));
        var logs = new CapturingLoggerProvider();
        var api = TenancyApiFactory.GrantAll(
            Fixture.AppConnectionString(database),
            services =>
            {
                services.AddLogging(builder => builder.AddProvider(logs));
                services.Configure<GenerationRoutingOptions>(options =>
                {
                    options.SmallModel = "small-model";
                    options.LargeModel = "large-model";
                    options.SmallMaxInputChars = 20000;
                    options.SmallMaxScopeItems = 40;
                });
                services.AddAuthoringGenerationJobs();
                services.AddSingleton<IAuthoringLlmGateway>(spy);
                services.AddSingleton<IPermissionEvaluator>(new GenerateOnlyEvaluator());
            });

        return new World(database, org, project, node, intake, template, user, membership, api, spy, logs);
    }

    private sealed class GenerateOnlyEvaluator : IPermissionEvaluator
    {
        public ValueTask<PermissionDecision> EvaluateAsync(
            string permission,
            IRequestPrincipal principal,
            IRequestTenantContext context,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(
                string.Equals(permission, "authoring:read", StringComparison.Ordinal)
                    ? PermissionDecision.Denied("forbidden")
                    : PermissionDecision.Granted);
    }
}
