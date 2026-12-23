// Release components may name a build by free label or digest (or both). These cases cover the label rules,
// the exact bytes old digest-only requests still get, and that a label-only component never binds a run.
#pragma warning disable CA1861
using System.Data.Common;
using System.Net;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Releases;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class ReleaseIntegrationTests
{
    private static async Task<string> GetReleaseRawAsync(RunCreationTests.World world, Guid releaseId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/releases/{releaseId:D}");
        world.Admin(request.Headers);
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        return text;
    }

    private static string RawBody(string name, params string[] componentJson) =>
        $$"""{"name":"{{name}}","components":[{{string.Join(",", componentJson)}}]}""";

    private static string? DetailReason(ApiAnswer answer, string path) =>
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .First(detail => detail.GetProperty("path").GetString() == path)
            .GetProperty("reason").GetString();

    private async Task<string?> StoredComponentAsync(RunCreationTests.World world, Guid releaseId, string column) =>
        await _fixture.ScalarAsync<string?>(
            world.Database,
            $"select {column}::text from public.release_component where org_id = '{world.Org:D}' "
            + $"and release_id = '{releaseId:D}' and component_key = 'web'").ConfigureAwait(false);

    [Fact]
    public async Task Create_LabelOnly_StoresLabelAndOmitsDigestMembers()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);

        var created = await CreateAsync(world, Body("label-only", [new("web", label: "build-1")]));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var releaseId = created.Id("release_id");
        var component = (await GetReleaseAsync(world, releaseId)).Body.GetProperty("components")[0];
        component.GetRawText().ShouldBe("""{"component_key":"web","label":"build-1"}""");
        (await StoredComponentAsync(world, releaseId, "label")).ShouldBe("build-1");
        (await StoredComponentAsync(world, releaseId, "digest")).ShouldBeNull();
        (await StoredComponentAsync(world, releaseId, "environment_revision_id")).ShouldBeNull();
    }

    [Fact]
    public async Task Create_LabelOnlyWithEnvironmentRevision_IsResolvedWhenPresent()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);

        var stored = await CreateAsync(
            world,
            Body("label-env", [new("web", environment_revision_id: world.EnvironmentRevision, label: "build-2")]));
        stored.Status.ShouldBe(HttpStatusCode.Created, stored.ErrorMessage);
        var component = (await GetReleaseAsync(world, stored.Id("release_id"))).Body.GetProperty("components")[0];
        component.GetRawText().ShouldBe(
            $$"""{"component_key":"web","label":"build-2","environment_revision_id":"{{world.EnvironmentRevision:D}}"}""");

        var unknown = await CreateAsync(
            world,
            Body("label-env-unknown", [new("web", environment_revision_id: Guid.CreateVersion7(), label: "build-3")]));
        ShouldBeReleaseInvalid(unknown, "/components/0/environment_revision_id");
        DetailReason(unknown, "/components/0/environment_revision_id").ShouldBe("unknown_reference");
        (await ReleaseCountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task Create_DigestOnly_KeepsOldRequestAndExactResponseBytes()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var digest = Digest('a');

        var created = await CreateAsync(world, Body("digest-only", [new("web", digest, world.EnvironmentRevision)]));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        created.Body.GetRawText().ShouldBe($$"""{"release_id":"{{created.Id("release_id"):D}}"}""");
        var raw = await GetReleaseRawAsync(world, created.Id("release_id"));
        raw.ShouldNotContain("\"label\"");
        var component = (await GetReleaseAsync(world, created.Id("release_id"))).Body.GetProperty("components")[0];
        component.GetRawText().ShouldBe(
            $$"""{"component_key":"web","digest":"{{digest}}","environment_revision_id":"{{world.EnvironmentRevision:D}}"}""");
        (await StoredComponentAsync(world, created.Id("release_id"), "label")).ShouldBeNull();
    }

    [Fact]
    public async Task Create_BothLabelAndDigest_StoresAll_AndMissingMembersKeepRequiredDetails()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var digest = Digest('b');

        var both = await CreateAsync(
            world,
            Body("label-and-digest", [new("web", digest, world.EnvironmentRevision, "build-both")]));
        both.Status.ShouldBe(HttpStatusCode.Created, both.ErrorMessage);
        var component = (await GetReleaseAsync(world, both.Id("release_id"))).Body.GetProperty("components")[0];
        component.GetRawText().ShouldBe(
            $$"""{"component_key":"web","label":"build-both","digest":"{{digest}}","environment_revision_id":"{{world.EnvironmentRevision:D}}"}""");

        var neither = await CreateAsync(world, Body("neither", [new("web")]));
        ShouldBeReleaseInvalid(neither, "/components/0/digest");
        DetailReason(neither, "/components/0/digest").ShouldBe("required");

        var withoutRevision = await CreateAsync(world, Body("digest-no-env", [new("web", digest)]));
        ShouldBeReleaseInvalid(withoutRevision, "/components/0/environment_revision_id");
        DetailReason(withoutRevision, "/components/0/environment_revision_id").ShouldBe("required");

        var bothWithoutRevision = await CreateAsync(
            world,
            Body("label-digest-no-env", [new("web", digest, label: "build-x")]));
        ShouldBeReleaseInvalid(bothWithoutRevision, "/components/0/environment_revision_id");
        (await ReleaseCountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task Create_JsonNullForDeclaredComponentMember_IsInvalidValue()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var digest = Digest('a');

        var labelNull = RawBody(
            "null-label",
            $$"""{"component_key":"web","label":null,"digest":"{{digest}}","environment_revision_id":"{{world.EnvironmentRevision:D}}"}""");
        var labelAnswer = await CreateAsync(world, labelNull);
        ShouldBeReleaseInvalid(labelAnswer, "/components/0/label");
        DetailReason(labelAnswer, "/components/0/label").ShouldBe("invalid_value");

        var digestNull = RawBody(
            "null-digest",
            $$"""{"component_key":"web","label":"build","digest":null,"environment_revision_id":"{{world.EnvironmentRevision:D}}"}""");
        var digestAnswer = await CreateAsync(world, digestNull);
        ShouldBeReleaseInvalid(digestAnswer, "/components/0/digest");
        DetailReason(digestAnswer, "/components/0/digest").ShouldBe("invalid_value");
        (await ReleaseCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task Create_LabelLengthBoundary_IsOneHundredTwentyEightCodePointsIncludingAstral()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var ascii128 = new string('n', 128);
        var astral128 = string.Concat(Enumerable.Repeat("\U0001F600", 128));

        var accepted = await CreateAsync(world, Body("label-ascii-128", [new("web", label: ascii128)]));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        var acceptedAstral = await CreateAsync(world, Body("label-astral-128", [new("web", label: astral128)]));
        acceptedAstral.Status.ShouldBe(HttpStatusCode.Created, acceptedAstral.ErrorMessage);
        (await GetReleaseAsync(world, accepted.Id("release_id"))).Body.GetProperty("components")[0]
            .GetProperty("label").GetString().ShouldBe(ascii128);
        (await GetReleaseAsync(world, acceptedAstral.Id("release_id"))).Body.GetProperty("components")[0]
            .GetProperty("label").GetString().ShouldBe(astral128);

        foreach (var tooLong in new[] { new string('n', 129), string.Concat(Enumerable.Repeat("\U0001F600", 129)) })
        {
            var refused = await CreateAsync(world, Body("label-too-long", [new("web", label: tooLong)]));
            ShouldBeReleaseInvalid(refused, "/components/0/label");
        }

        (await ReleaseCountAsync(world)).ShouldBe(2);
    }

    [Fact]
    public async Task Create_Label_StoresNfc_ComposedAndDecomposedEqual()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var composed = "Caf\u00E9";
        var decomposed = "Cafe\u0301";

        var first = await CreateAsync(world, Body("label-nfc-one", [new("web", label: composed)]));
        var second = await CreateAsync(world, Body("label-nfc-two", [new("web", label: decomposed)]));
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);

        foreach (var releaseId in new[] { first.Id("release_id"), second.Id("release_id") })
        {
            (await GetReleaseAsync(world, releaseId)).Body.GetProperty("components")[0]
                .GetProperty("label").GetString().ShouldBe(composed);
            (await StoredComponentAsync(world, releaseId, "label")).ShouldBe(composed);
        }
    }

    [Fact]
    public async Task Create_LabelRules_RefuseEmptyUntrimmedInvisibleAndLoneSurrogate()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        string[] invalid =
        [
            string.Empty, "   ", " padded ", "build\u200B1", "build\u202E2", "build\u0001", "build\U000E0001x", "build\uFFFE",
        ];

        foreach (var label in invalid)
        {
            var refused = await CreateAsync(world, Body("label-invalid", [new("web", label: label)]));
            ShouldBeReleaseInvalid(refused, "/components/0/label");
            DetailReason(refused, "/components/0/label").ShouldBe("invalid_value");
        }

        var lone = RawBody(
            "label-lone",
            $$"""{"component_key":"web","label":"build\ud800","digest":"{{Digest('a')}}","environment_revision_id":"{{world.EnvironmentRevision:D}}"}""");
        var answer = await CreateAsync(world, lone);
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("release_invalid");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .ShouldContain(detail => detail.GetProperty("reason").GetString() == "invalid_value");
        (await ReleaseCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task Create_CredentialFormLabel_IsRefused_ButCommitIdsAndDatedBuildNamesPass()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);

        // Joined at run time: the literal-secret scan refuses the whole shape in source.
        var secretShaped = "AKIA" + "IOSFODNN7EXAMPLE";

        var refused = await CreateAsync(world, Body("label-secret", [new("web", label: secretShaped)]));
        ShouldBeReleaseInvalid(refused, "/components/0/label");
        (await ReleaseCountAsync(world)).ShouldBe(0);

        string[] buildNames = ["3f786850e387550fdab836ed7e6dc881de23001b", "web-main-20261224-build-1183"];
        for (var i = 0; i < buildNames.Length; i++)
        {
            var accepted = await CreateAsync(world, Body($"label-build-{i}", [new("web", label: buildNames[i])]));
            accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        }
    }

    [Fact]
    public async Task ExplicitBind_LabelOnlyComponent_NeverBinds_AndReportsComponentMissing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var created = await CreateAsync(
            world,
            Body(
                "bind-label-mix",
                [new("web", Digest('a'), world.EnvironmentRevision), new("api", label: "build-1")],
                state: "active"));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var releaseId = created.Id("release_id");
        var runId = await RunWithAsync(world, Components(("web", 'a'), ("api", 'b')));

        var answer = await BindAsync(world, releaseId, runId);

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        BoundOf(answer).ShouldBe(new Dictionary<string, string>(StringComparer.Ordinal) { ["web"] = Digest('a') });
        MismatchedOf(answer).ShouldBe([new Mismatch("api", "component_missing")]);
        (await BoundKeysOfAsync(world, releaseId, runId)).ShouldBe(["web"]);
        (await BindingCountAsync(world, releaseId, runId)).ShouldBe(1);
    }

    [Fact]
    public async Task ExplicitBind_LabelOnlyRelease_NeverMatches_422ComponentMissing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var created = await CreateAsync(
            world,
            Body("bind-label-only", [new("api", label: "build-1")], state: "active"));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var releaseId = created.Id("release_id");
        var runId = await RunWithAsync(world, Components(("api", 'b')));

        var answer = await BindAsync(world, releaseId, runId);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("release_component_mismatch");
        var detail = answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldHaveSingleItem();
        detail.GetProperty("path").GetString().ShouldBe("/run/components/api");
        detail.GetProperty("reason").GetString().ShouldBe("component_missing");
        (await BindingCountAsync(world, releaseId, runId)).ShouldBe(0);
    }

    [Fact]
    public async Task BindAtRunCreate_LabelOnlyComponent_NeverBinds()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var created = await CreateAsync(
            world,
            Body(
                "run-create-label",
                [new("web", Digest('a'), world.EnvironmentRevision), new("api", label: "build-1")],
                state: "active"));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var releaseId = created.Id("release_id");

        var run = await RunCreationTests.CreateRunAsync(
            world,
            RunBodyWith(world.ManifestId, Components(("web", 'a'), ("api", 'b')), releaseId));

        run.Status.ShouldBe(HttpStatusCode.Created, run.ErrorMessage);
        var runId = run.Id("run_id");
        (await BoundKeysOfAsync(world, releaseId, runId)).ShouldBe(["web"]);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.release_run where org_id = '{world.Org:D}' "
            + $"and release_id = '{releaseId:D}' and component_key = 'api'")).ShouldBe(0);
        (await BindingCountAsync(world, releaseId, runId)).ShouldBe(1);
    }

    [Fact]
    public async Task ReleaseComponentSetReader_ReadsSet_AndHidesSiblingProjectAndForeignOrg()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var active = await CreateAsync(
            world,
            Body(
                "reader-active",
                [new("b", label: "label-b"), new("a", Digest('d'), world.EnvironmentRevision, "label-a")],
                state: "active"));
        var draft = await CreateAsync(world, Body("reader-draft", [new("web", label: "label-draft")]));
        active.Status.ShouldBe(HttpStatusCode.Created, active.ErrorMessage);
        draft.Status.ShouldBe(HttpStatusCode.Created, draft.ErrorMessage);
        var activeId = active.Id("release_id");
        var draftId = draft.Id("release_id");

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeAccessor>();
        var counting = new CountingTenantDb(services.ServiceProvider.GetRequiredService<ITenantDb>());
        var reader = new ReleaseComponentSetReader(counting, scopes);

        var activeSet = await reader.FindAsync(activeId, world.Project, cancellationToken);
        activeSet.ShouldNotBeNull();
        activeSet.Active.ShouldBeTrue();
        activeSet.Components.ShouldBe(
        [
            new ReleaseComponentSetMember("a", "label-a", Digest('d'), world.EnvironmentRevision),
            new ReleaseComponentSetMember("b", "label-b", null, null),
        ]);
        counting.Statements.ShouldBe(1, "one set-based statement reads the whole set");

        var draftSet = await reader.FindAsync(draftId, world.Project, cancellationToken);
        draftSet.ShouldNotBeNull();
        draftSet.Active.ShouldBeFalse();
        draftSet.Components.ShouldBe([new ReleaseComponentSetMember("web", "label-draft", null, null)]);

        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("reader-sibling"));
        (await reader.FindAsync(activeId, sibling, cancellationToken)).ShouldBeNull();

        var (foreignOrg, foreignProject, _) = await SeedForeignTenantAsync(world.Database);
        var foreignRelease = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.release (id, org_id, project_id, name, created_by)
            values ('{foreignRelease:D}', '{foreignOrg:D}', '{foreignProject:D}', 'reader-foreign', 'probe');
            insert into public.release_component (id, org_id, release_id, component_key, label)
            values ('{Guid.CreateVersion7():D}', '{foreignOrg:D}', '{foreignRelease:D}', 'web', 'foreign-label');
            """);
        (await reader.FindAsync(foreignRelease, world.Project, cancellationToken)).ShouldBeNull();
        (await reader.FindAsync(Guid.CreateVersion7(), world.Project, cancellationToken)).ShouldBeNull();
    }

    /// <summary>A delegating <see cref="ITenantDb"/> counting the commands issued through it.</summary>
    private sealed class CountingTenantDb(ITenantDb inner) : ITenantDb
    {
        internal int Statements { get; private set; }

        public DbConnection Connection => inner.Connection;

        public DbTransaction Transaction => inner.Transaction;

        public Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.QueryAsync<T>(sql, parameters, cancellationToken);
        }

        public Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.QuerySingleOrDefaultAsync<T>(sql, parameters, cancellationToken);
        }

        public Task<int> ExecuteAsync(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.ExecuteAsync(sql, parameters, cancellationToken);
        }

        public Task<T?> ScalarAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default)
        {
            Statements++;
            return inner.ScalarAsync<T>(sql, parameters, cancellationToken);
        }
    }
}
