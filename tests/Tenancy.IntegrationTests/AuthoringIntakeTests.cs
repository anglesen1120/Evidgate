using System.Net;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Intake;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class AuthoringIntakeTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task TextLimitsBoundaries()
    {
        await using var world = await IntakeApiWorld.StartAsync(fixture);
        var max = new string('x', 199998) + "e\u0301\U0001F600";
        var key = NewKey();
        var body = new { kind = "text", text = max, feature_node_id = world.Node };
        var created = await world.PostAsync(body, key);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        created.Text("state").ShouldBe("ready");
        var id = created.Id("intake_id");
        var replay = await world.PostAsync(body, key);
        JsonElement.DeepEquals(created.Body, replay.Body).ShouldBeTrue();
        var view = await world.Client.SendAsync(HttpMethod.Get, $"{world.Path}/{id}", world.As);
        view.Status.ShouldBe(HttpStatusCode.OK);
        view.Body.GetProperty("extracted_char_count").GetInt32().ShouldBe(200000);
        view.Body.TryGetProperty("extracted_text", out _).ShouldBeFalse();
        (await fixture.ScalarAsync<string>(world.Database, $"select right(extracted_text, 2) from public.authoring_intake where id = '{id}'")).ShouldBe("é\U0001F600");
        (await fixture.ScalarAsync<int>(world.Database, $"select count(*)::int from public.audit_log where org_id='{world.Org}' and object_id='{id}' and action='authoring.intake.create'")).ShouldBe(1);
        await RefusedTextAsync(world, max + "x", "size_limit_exceeded");
        await RefusedTextAsync(world, "", "empty_input");
        (await fixture.ScalarAsync<int>(world.Database, $"select count(*)::int from public.authoring_intake where org_id='{world.Org}'")).ShouldBe(1);
    }

    [Fact]
    public async Task SecretShapedTextRefused()
    {
        await using var world = await IntakeApiWorld.StartAsync(fixture);
        var clean = await world.PostAsync(new { kind = "text", feature_node_id = world.Node, text = "Check the sign-in screen" });
        clean.Status.ShouldBe(HttpStatusCode.Created);
        const string marker = "NotARealCredential";
        var refused = await world.PostAsync(new { kind = "text", feature_node_id = world.Node, text = "Bearer " + marker });
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.Body.GetRawText().ShouldNotContain(marker);
        var token = "gh" + "p_" + "0123456789abcdefghijABCDEFGHIJ456789";
        foreach (var shaped in new[] { $"see**{token}**now", $"key:{token}", "Mật khẩu: password" + "=hunter2" })
        {
            var wrapped = await world.PostAsync(new { kind = "text", feature_node_id = world.Node, text = shaped });
            wrapped.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, shaped);
            wrapped.Body.GetRawText().ShouldContain("secret_value_detected");
            wrapped.Body.GetRawText().ShouldNotContain(token);
        }

        (await fixture.ScalarAsync<int>(world.Database, $"select count(*)::int from public.authoring_intake where org_id='{world.Org}'")).ShouldBe(1);

        var guidance = await world.PostAsync(new { kind = "text", feature_node_id = world.Node, text = "Include basic positive/negative cases." });
        guidance.Status.ShouldBe(HttpStatusCode.Created, guidance.ErrorMessage);
    }

    [Fact]
    public async Task Document_DuplicateArtifact409_UnknownMediaAndOversizeAreRefused()
    {
        await using var world = await IntakeApiWorld.StartAsync(fixture);
        var artifact = await world.ArtifactAsync("requirement_document", "application/pdf", 123);
        var bad = await world.PostAsync(new { kind = "pdf", feature_node_id = world.Node, artifact_id = artifact, media_type = "image/png" });
        Reason(bad).ShouldBe("media_type_not_allowed");
        var large = await world.PostAsync(new { kind = "pdf", feature_node_id = world.Node, artifact_id = artifact, bytes = 25L * 1024 * 1024 + 1 });
        Reason(large).ShouldBe("size_limit_exceeded");
        var body = new { kind = "pdf", feature_node_id = world.Node, artifact_id = artifact };
        var accepted = await world.PostAsync(body);
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        accepted.Text("state").ShouldBe("received");
        var view = await world.Client.SendAsync(HttpMethod.Get, $"{world.Path}/{accepted.Id("intake_id")}", world.As);
        view.Text("eta_class").ShouldBe("short");
        var conflict = await world.PostAsync(body);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
    }

    [Fact]
    public async Task PayloadTooLarge_PrecedesJsonParsing()
    {
        await using var world = await IntakeApiWorld.StartAsync(fixture);
        var answer = await world.Client.SendRawAsync(HttpMethod.Post, world.Path, world.As, new string('!', 1024 * 1024 + 1));
        answer.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        answer.ErrorCode.ShouldBe("payload_too_large");
    }

    [Fact]
    public async Task ScopeAndPermissions_RefuseForeignAndSiblingResources()
    {
        await using var world = await IntakeApiWorld.StartAsync(fixture);
        await using var other = await IntakeApiWorld.StartAsync(fixture);
        var body = new { kind = "text", feature_node_id = world.Node, text = "Review navigation" };
        var accepted = await world.PostAsync(body);
        accepted.Status.ShouldBe(HttpStatusCode.Created);
        var detail = $"{world.Path}/{accepted.Id("intake_id")}";
        (await other.Client.SendAsync(HttpMethod.Get, detail, other.As)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.PostAsync(new { kind = "text", feature_node_id = other.Node, text = "Foreign" })).Status.ShouldBe(HttpStatusCode.NotFound);
        var viewer = await AddMemberAsync(fixture, world.Database, world.Org, "viewer");
        var caller = TenancyApiFactory.Resolved(user: viewer, orgHeader: world.Org);
        (await world.Client.SendAsync(HttpMethod.Get, detail, caller)).Status.ShouldBe(HttpStatusCode.OK);
        (await world.Client.SendAsync(HttpMethod.Post, world.Path, caller, body, NewKey())).Status.ShouldBe(HttpStatusCode.Forbidden);
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("sibling"));
        var scoped = TenancyApiFactory.Caller(org: world.Org, user: world.User, project: sibling);
        var mismatch = await world.Client.SendAsync(HttpMethod.Get, detail, scoped);
        mismatch.Status.ShouldBe(HttpStatusCode.Forbidden);
        mismatch.ErrorCode.ShouldBe("project_scope_mismatch");
        var inScope = TenancyApiFactory.Caller(org: world.Org, user: world.User, project: world.Project);
        (await world.Client.SendAsync(HttpMethod.Get, detail, inScope)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task StatusRead_InvalidStoredCaps_ReportsLongEtaClass()
    {
        await using var world = await IntakeApiWorld.StartAsync(fixture);
        var unreadable = "{}";
        var outOfRange = IntakeCapsJson.Serialize(IntakeCaps.Default with { MaxConcurrentExtractionsPerTenant = 0 });

        foreach (var caps in new[] { unreadable, outOfRange })
        {
            var id = await InsertReceivedTextIntakeAsync(world, caps);
            var view = await world.Client.SendAsync(HttpMethod.Get, $"{world.Path}/{id}", world.As);

            view.Status.ShouldBe(HttpStatusCode.OK);
            view.Text("eta_class").ShouldBe("long");
        }

        var control = await InsertReceivedTextIntakeAsync(world, IntakeCapsJson.Serialize(IntakeCaps.Default));
        var valid = await world.Client.SendAsync(HttpMethod.Get, $"{world.Path}/{control}", world.As);
        valid.Status.ShouldBe(HttpStatusCode.OK);
        valid.Text("eta_class").ShouldBe("short");
    }

    [Fact]
    public async Task StatusRead_TinyTimeoutAtMaxConcurrency_DoesNotOverflowEtaProduct()
    {
        await using var world = await IntakeApiWorld.StartAsync(fixture);
        var caps = IntakeCapsJson.Serialize(IntakeCaps.Default with
        {
            ExtractionTimeout = TimeSpan.FromTicks(1),
            MaxConcurrentExtractionsPerTenant = IntakeCapsRules.MaxConcurrentExtractionsCeiling,
        });
        var id = await InsertReceivedTextIntakeAsync(world, caps);

        var view = await world.Client.SendAsync(HttpMethod.Get, $"{world.Path}/{id}", world.As);

        view.Status.ShouldBe(HttpStatusCode.OK);
        view.Text("eta_class").ShouldBe("short", "the queue is empty and the bound is far above it");
    }

    private static async Task<Guid> InsertReceivedTextIntakeAsync(IntakeApiWorld world, string capsJson)
    {
        var id = Guid.CreateVersion7();

        await world.Fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.authoring_intake (id, org_id, project_id, feature_node_id, kind, input_text, media_type, declared_bytes, caps)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', '{world.Node:D}', 'text', 'x', 'text/plain', 1, '{capsJson}'::jsonb);
            """);

        return id;
    }

    private static async Task RefusedTextAsync(IntakeApiWorld world, string text, string reason) =>
        Reason(await world.PostAsync(new { kind = "text", feature_node_id = world.Node, text })).ShouldBe(reason);

    private static string? Reason(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        return answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString();
    }
}
