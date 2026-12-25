using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance rows 2 and 3: admission switches and every named refusal leave no run, job, document, request,
/// outbox or audit row. Each refusal world ends with a valid request as its positive control.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunRefusalTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task HostedRun_AdmissionOff_Is409Disabled_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(
            fixture, hosts, configuration: new Dictionary<string, string?>());

        var answer = await hosted.CreateAsync();

        answer.Status.ShouldBe(HttpStatusCode.Conflict);
        answer.ErrorCode.ShouldBe("hosted_admission_disabled");
        await hosted.AssertWroteNothingAsync();
        await using var admitted = await HostedRunWorld.StartAsync(fixture, hosts);
        await PositiveControlAsync(admitted);
    }

    [Fact]
    public async Task HostedRun_AdmissionOnWithoutImageDigest_Is409RunnerImageMissing_AndWritesNothing()
    {
        var configuration = new Dictionary<string, string?> { ["EVIDGATE:Hosted:AdmissionEnabled"] = "true" };
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, configuration: configuration);

        var answer = await hosted.CreateAsync();

        answer.Status.ShouldBe(HttpStatusCode.Conflict);
        answer.ErrorCode.ShouldBe("hosted_runner_image_missing");
        await hosted.AssertWroteNothingAsync();
        await using var admitted = await HostedRunWorld.StartAsync(fixture, hosts);
        await PositiveControlAsync(admitted);
    }

    [Fact]
    public async Task HostedRun_WrongContentHash_IsRefusedWithHashMismatchCode_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var body = hosted.Body();
        body["content_hash"] = "sha256:" + new string('b', 64);

        var answer = await HostedRunWorld.PostAsync(hosted, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("script_revision_hash_mismatch");
        await hosted.AssertWroteNothingAsync();
        await PositiveControlAsync(hosted);
    }

    [Fact]
    public async Task HostedRun_RevisionOfAnotherProjectOrOrg_Is422NotApproved_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var otherProject = await hosted.Tests.SeedOtherProjectAsync(hosted.World);
        var otherScript = await hosted.Tests.SeedScriptAsync(hosted.World, approved: true, project: otherProject);
        var otherRevision = await RevisionIdAsync(hosted, otherScript);
        var otherOrg = Guid.CreateVersion7();
        await hosted.Tests.ExecuteAsync(
            hosted.World,
            "insert into public.organization (id, name, slug) values (@id, 'Other', @slug)",
            ("id", otherOrg), ("slug", $"o-{otherOrg:N}"[..20]));
        var otherOrgProject = await hosted.Tests.InsertProjectAsync(hosted.World, otherOrg);
        var otherOrgScript = await hosted.Tests.SeedScriptAsync(
            hosted.World, approved: true, project: otherOrgProject, org: otherOrg);
        var otherOrgRevision = await RevisionIdAsync(hosted, otherOrgScript);

        var cases = new (Guid Revision, string Hash, Guid Origin)[]
        {
            (otherRevision, otherScript.Hash, hosted.OriginId),
            (otherOrgRevision, otherOrgScript.Hash, hosted.OriginId),
            (Guid.CreateVersion7(), hosted.Script.Hash, hosted.OriginId),
        };
        foreach (var (revision, hash, origin) in cases)
        {
            var body = hosted.Body();
            body["script_revision_id"] = revision.ToString();
            body["content_hash"] = hash;
            body["origin_id"] = origin.ToString();
            var answer = await HostedRunWorld.PostAsync(hosted, body);

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("script_revision_not_approved");
            await hosted.AssertWroteNothingAsync();
        }

        await PositiveControlAsync(hosted);
    }

    [Fact]
    public async Task HostedRun_RetiredRevision_Is422Retired_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var retired = await hosted.Tests.SeedScriptAsync(hosted.World, approved: true);
        foreach (var sql in new[]
        {
            "update public.generated_script set state = 'active' where id = @id",
            "update public.generated_script set state = 'flaky' where id = @id",
            "update public.generated_script set state = 'retired', retire_reason = 'withdrawn' where id = @id",
        })
        {
            await hosted.Tests.ExecuteAsync(hosted.World, sql, ("id", retired.Script));
        }

        var revision = await RevisionIdAsync(hosted, retired);
        var body = hosted.Body();
        body["script_revision_id"] = revision.ToString();
        body["content_hash"] = retired.Hash;

        var answer = await HostedRunWorld.PostAsync(hosted, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("script_revision_retired");
        await hosted.AssertWroteNothingAsync();
    }

    [Fact]
    public async Task HostedRun_OriginOfAnotherProjectOrRemoved_Is422OriginUnknown_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var otherProject = await hosted.Tests.SeedOtherProjectAsync(hosted.World);
        var foreign = await hosted.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{otherProject}/hosted-origins", hosted.Admin,
            new { origin = "https://other.example.com" }, NewKey());
        foreign.Status.ShouldBe(HttpStatusCode.Created, foreign.ErrorMessage);
        var removed = await HostedRunWorld.AddOriginAsync(hosted.World, "https://gone.example.com");
        removed.Status.ShouldBe(HttpStatusCode.Created, removed.ErrorMessage);
        (await HostedRunWorld.RemoveOriginAsync(hosted, removed.Id())).Status.ShouldBe(HttpStatusCode.NoContent);

        foreach (var originId in new[] { foreign.Id(), removed.Id() })
        {
            var body = hosted.Body();
            body["origin_id"] = originId.ToString();
            var answer = await HostedRunWorld.PostAsync(hosted, body);

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("hosted_origin_unknown");
            await hosted.AssertWroteNothingAsync();
        }

        await PositiveControlAsync(hosted);
    }

    [Fact]
    public async Task HostedRun_ManifestOfAnotherProject_Is404_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var otherProject = await hosted.Tests.SeedOtherProjectAsync(hosted.World);
        var foreignManifest = Guid.CreateVersion7();
        await hosted.Tests.ExecuteAsync(
            hosted.World,
            "insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, "
            + "environment_revision_id, shard_plan, matrix, env_needs, planned_count, document, verified_by) "
            + "values (@id, @org, @project, @hash, 1, @suite_revision, @environment_revision, '{}'::jsonb, "
            + "'{}'::jsonb, '{}'::jsonb, 0, '{}'::jsonb, 'test')",
            ("id", foreignManifest), ("org", hosted.Org), ("project", otherProject),
            ("hash", "sha256:" + new string('d', 64)), ("suite_revision", hosted.World.SuiteRevision),
            ("environment_revision", hosted.World.EnvironmentRevision));
        var body = hosted.Body();
        body["manifest_id"] = foreignManifest.ToString();

        var answer = await HostedRunWorld.PostAsync(hosted, body);

        answer.Status.ShouldBe(HttpStatusCode.NotFound);
        answer.ErrorCode.ShouldBe("not_found");
        await hosted.AssertWroteNothingAsync();
        await PositiveControlAsync(hosted);
    }

    [Fact]
    public async Task HostedRun_ManifestPlanningAnotherCaseOrTwoShards_Is422PlanMismatch_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, cases: 2);
        var extraCase = RunCreationTests.Manifest(hosted.World.SuiteRevision, hosted.World.Cases, variants: 1, shards: 1);
        extraCase["environment_revision_id"] = hosted.World.EnvironmentRevision.ToString();
        var extraId = await RunCreationTests.UploadAsync(hosted.Client, hosted.Admin, hosted.Project, extraCase);
        var twoShards = RunCreationTests.Manifest(hosted.World.SuiteRevision, [hosted.World.Cases[1]], variants: 1, shards: 2);
        twoShards["environment_revision_id"] = hosted.World.EnvironmentRevision.ToString();
        var otherCaseId = await RunCreationTests.UploadAsync(hosted.Client, hosted.Admin, hosted.Project, twoShards);

        foreach (var manifestId in new[] { extraId, otherCaseId })
        {
            var body = hosted.Body();
            body["manifest_id"] = manifestId.ToString();
            var answer = await HostedRunWorld.PostAsync(hosted, body);

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("hosted_plan_mismatch");
            await hosted.AssertWroteNothingAsync();
        }

        var valid = hosted.Body();
        valid["manifest_id"] = hosted.ManifestId.ToString();
        (await HostedRunWorld.PostAsync(hosted, valid)).Status.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task HostedRun_BuildRefusals_Are422RequiredOrAmbiguous_AndWriteNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var cases = new (JsonObject Components, string Code)[]
        {
            (new JsonObject { ["api"] = "not-a-digest" }, "hosted_run_build_required"),
            (new JsonObject { ["api"] = JobSpecSamples.AppDigest, ["web"] = JobSpecSamples.SecondaryDigest }, "hosted_run_build_ambiguous"),
        };
        foreach (var (components, code) in cases)
        {
            var body = hosted.Body();
            body["components"] = components;
            var answer = await HostedRunWorld.PostAsync(hosted, body);

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe(code);
            await hosted.AssertWroteNothingAsync();
        }

        await PositiveControlAsync(hosted);
    }

    [Fact]
    public async Task HostedRun_ClosedBodyRefusals_Are422RequestInvalid_AndWriteNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var cases = new (string Member, JsonNode? Value)[]
        {
            ("image", JsonValue.Create("sha256:" + new string('9', 64))),
            ("url", JsonValue.Create("https://example.com")),
            ("rerun_scope", JsonValue.Create("full")),
        };
        foreach (var (member, value) in cases)
        {
            var body = hosted.Body();
            body[member] = value;
            var answer = await HostedRunWorld.PostAsync(hosted, body);

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("request_invalid");
            await hosted.AssertWroteNothingAsync();
        }

        var missing = hosted.Body();
        missing.Remove("origin_id");
        var missingAnswer = await HostedRunWorld.PostAsync(hosted, missing);
        missingAnswer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        missingAnswer.ErrorCode.ShouldBe("request_invalid");
        await hosted.AssertWroteNothingAsync();
        await PositiveControlAsync(hosted);
    }

    [Fact]
    public async Task HostedRun_Rerun_Is422RerunUnsupported_AndWritesNoSecondRun()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        foreach (var scope in new[] { "full", "failed_subset" })
        {
            var answer = await hosted.Client.SendAsync(
                HttpMethod.Post, $"/v1/runs/{runId:D}/rerun", hosted.Admin,
                new { rerun_scope = scope }, NewKey());

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("hosted_run_rerun_unsupported");
        }

        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.run where org_id = '{hosted.Org:D}'")).ShouldBe(1);
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.job where org_id = '{hosted.Org:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task HostedRun_MemberWithoutPermission_Is403Forbidden_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var user = await AddMemberAsync(fixture, hosted.Database, hosted.Org, "viewer");
        var caller = TenancyApiFactory.Resolved(user: user, orgHeader: hosted.Org);

        var answer = await HostedRunWorld.PostAsync(hosted, hosted.Body(), caller: caller);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.ErrorCode.ShouldBe("forbidden");
        await hosted.AssertWroteNothingAsync();
        await PositiveControlAsync(hosted);
    }

    private static readonly string[] TokenPermissions = ["project:read", "run:read"];

    [Fact]
    public async Task HostedRun_ProjectApiTokenOrCiToken_Is403Forbidden_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        await using var ciApi = TenancyApiFactory.Ci(
            fixture.AppConnectionString(hosted.Database), HostedRunWorld.Admitted());
        using var ci = ciApi.CreateClient();
        var minted = await ci.SendAsync(
            HttpMethod.Post, $"/v1/projects/{hosted.Project:D}/api-tokens", hosted.Admin,
            new { name = "hosted", permissions = TokenPermissions, expires_at = DateTimeOffset.UtcNow.AddDays(2) });
        minted.Status.ShouldBe(HttpStatusCode.OK, minted.ErrorMessage);
        var ingest = await ci.SendAsync(
            HttpMethod.Post, $"/v1/projects/{hosted.Project}/ingest-tokens", hosted.Admin, new { name = "hosted" });
        var exchanged = await ci.SendAsync(
            HttpMethod.Post, "/v1/ci/token", _ => { }, new { ingest_token = ingest.Text("secret")! });
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);

        foreach (var token in new[] { minted.Text("token")!, exchanged.Text("token")! })
        {
            Action<HttpRequestHeaders> bearer = headers =>
                headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var answer = await ci.SendAsync(
                HttpMethod.Post, $"/v1/projects/{hosted.Project:D}/hosted-runs", bearer, hosted.Body(), NewKey());

            answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.Body.GetRawText());
            answer.ErrorCode.ShouldBe("forbidden");
            await hosted.AssertWroteNothingAsync();
        }

        await PositiveControlAsync(hosted);
    }

    [Fact]
    public async Task HostedRun_CollectionTimeoutShorterThanExecution_Is422TimeoutTooLong_AndWritesNothing()
    {
        var configuration = HostedRunWorld.Admitted();
        configuration["EVIDGATE:Runs:DefaultCollectionTimeout"] = "00:05:00";
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, configuration: configuration);

        var answer = await hosted.CreateAsync();

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("hosted_run_timeout_too_long");
        await hosted.AssertWroteNothingAsync();
        await using var admitted = await HostedRunWorld.StartAsync(fixture, hosts);
        await PositiveControlAsync(admitted);
    }

    [Fact]
    public async Task HostedRun_RevisionWithoutTestCase_Is422ScriptCaseMissing_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var noCase = await hosted.Tests.SeedScriptAsync(hosted.World, approved: true, linkTestCase: false);
        var revision = await RevisionIdAsync(hosted, noCase);
        var body = hosted.Body();
        body["script_revision_id"] = revision.ToString();
        body["content_hash"] = noCase.Hash;

        var answer = await HostedRunWorld.PostAsync(hosted, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("hosted_script_case_missing");
        await hosted.AssertWroteNothingAsync();
        await PositiveControlAsync(hosted);
    }

    private static async Task<Guid> RevisionIdAsync(HostedRunWorld hosted, RunCreationTests.SeededScript script) =>
        await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database,
            $"select id from public.script_revision where org_id = '{hosted.Org:D}' "
            + $"and script_id = '{script.Script:D}'");

    private static async Task PositiveControlAsync(HostedRunWorld hosted)
    {
        var answer = await hosted.CreateAsync();
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.Body.GetRawText());
    }
}
