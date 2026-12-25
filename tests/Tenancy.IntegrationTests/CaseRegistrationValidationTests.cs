using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The caps and strict shapes of the CI case-registration body and its suites manifest: every refusal is a 4xx
/// (422, or 400 for an unreadable body), never a 500, and writes nothing; the at-limit values are accepted.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseRegistrationValidationTests(PostgresTenancyFixture fixture)
{
    private const string IdA = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f";
    private const string IdB = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e60";
    private const string Commit1 = "aaaaaaa1111111";
    private const int MaxContentChars = 2 * 1024 * 1024;
    private const int MaxManifestChars = 1024 * 1024;

    private readonly PostgresTenancyFixture _fixture = fixture;

    private static string[] Scopes => ["case:write", "suite:write"];

    [Fact]
    public async Task Push_BadCommitSha_Is422_InvalidFormat_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var before = await world.SnapshotAsync();
        var file = new[] { ("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)) };

        foreach (var sha in new[] { "AAAAAAA1111111", "abc", "zzzzzzz", "abc def" })
        {
            var answer = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(sha, file));
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, sha);
            answer.ErrorCode.ShouldBe("request_invalid");
            CaseRegistrationWorld.Details(answer).ShouldContain(("/commit_sha", "invalid_format"), sha);
        }

        (await world.SnapshotAsync()).ShouldBe(before);
    }

    [Theory]
    [InlineData("aaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task Push_CommitShaAtTheLimit_IsAccepted(string sha)
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;

        var answer = await world.PushAsync(bearer, null,
            CaseRegistrationWorld.Body(sha, [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA))]));

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("cases").GetProperty("registered").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Push_FileCapOneOver_Is422_TooMany_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var before = await world.SnapshotAsync();
        var files = Enumerable.Range(0, 5001).Select(i => ($"t/{i}.spec.ts", "test('x', () => {});")).ToArray();

        var answer = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1, files));

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("request_invalid");
        CaseRegistrationWorld.Details(answer).ShouldContain(("/files", "too_many"));
        (await world.SnapshotAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Push_ContentOneOverTheCharCap_Is422_TooLarge_AndAtTheCapIsAccepted()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var prefix = $"// evidgate.id: {IdA}\n";
        var over = prefix + new string('x', MaxContentChars - prefix.Length + 1);

        var refused = await world.PushAsync(bearer, null,
            CaseRegistrationWorld.Body(Commit1, [("a.spec.ts", over)]));
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("request_invalid");
        CaseRegistrationWorld.Details(refused).ShouldContain(("/files/0/content", "too_large"));
        (await world.CountAsync("test_case")).ShouldBe(0);

        var atCap = prefix + new string('x', MaxContentChars - prefix.Length);
        var accepted = await world.PushAsync(bearer, null,
            CaseRegistrationWorld.Body(Commit1, [("a.spec.ts", atCap)]));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        accepted.Body.GetProperty("cases").GetProperty("registered").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Push_BadOrDuplicatePaths_Are422_AndWriteNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var before = await world.SnapshotAsync();

        foreach (var path in new[] { "/abs/a.spec.ts", "a/../b.spec.ts", "a/./b.spec.ts", "a\\b.spec.ts", "a\u0001b.spec.ts", "dir/", "" })
        {
            var answer = await world.PushAsync(bearer, null,
                CaseRegistrationWorld.Body(Commit1, [(path, CaseRegistrationWorld.Annotated(IdA))]));
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, path);
            answer.ErrorCode.ShouldBe("request_invalid");
            CaseRegistrationWorld.Details(answer).ShouldContain(("/files/0/path", "invalid_value"), path);
        }

        var duplicate = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("a.spec.ts", CaseRegistrationWorld.Annotated(IdB))]));
        duplicate.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        CaseRegistrationWorld.Details(duplicate).ShouldContain(("/files/1/path", "duplicate"));
        (await world.SnapshotAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Push_UnknownJsonProperty_Is422_Invalid_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var before = await world.SnapshotAsync();
        var raw = $$"""{"commit_sha":"{{Commit1}}","files":[{"path":"a.spec.ts","content":"test('x')"}],"extra":1}""";

        var answer = await world.PushAsync(bearer, null, raw);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("request_invalid");
        CaseRegistrationWorld.Details(answer).ShouldContain(detail => detail.Reason == "invalid");
        (await world.SnapshotAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Push_InvalidUtf8Body_Is4xx_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var before = await world.SnapshotAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/projects/{world.Project:D}/case-registrations")
        {
            Content = new ByteArrayContent([0x7B, 0xFF, 0x7D]),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var response = await bearer.SendAsync(request, TestContext.Current.CancellationToken);

        ((int)response.StatusCode).ShouldBeInRange(400, 499);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await world.SnapshotAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Push_MalformedManifest_Is422_NonYaml_OrSchema_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var before = await world.SnapshotAsync();
        (string Path, string Content)[] files = [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA))];

        await AssertManifestRefusedAsync(world, bearer, Commit1, files, "version: 1\nsuites: &smoke []\n",
            ("/suites_manifest", "not_plain_yaml"));
        await AssertManifestRefusedAsync(world, bearer, Commit1, files, "version: 1\nsuites: *smoke\n",
            ("/suites_manifest", "not_plain_yaml"));
        await AssertManifestRefusedAsync(world, bearer, Commit1, files, "version: 1\nsuites: [[[[[[[[[[1]]]]]]]]]]\n",
            ("/suites_manifest", "not_plain_yaml"));
        await AssertManifestRefusedAsync(world, bearer, Commit1, files,
            "version: 1\nsuites:\n  - slug: smoke\n    name: One\n    members: []\n  - slug: smoke\n    name: Two\n    members: []\n",
            ("/suites_manifest/suites/1/slug", "duplicate"));
        await AssertManifestRefusedAsync(world, bearer, Commit1, files,
            "version: 1\nsuites: []\n# " + new string('x', MaxManifestChars),
            ("/suites_manifest", "too_large"));

        foreach (var schema in new[]
                 {
                     "version: 1\nsuites: []\nextra: true\n",
                     "version: 2\nsuites: []\n",
                     "version: 1\nsuites:\n  - slug: Smoke\n    name: One\n    members:\n",
                 })
        {
            var answer = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1, files, schema));
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, schema);
            answer.ErrorCode.ShouldBe("request_invalid");
            CaseRegistrationWorld.Details(answer).ShouldContain(detail => detail.Path.StartsWith("/suites_manifest", StringComparison.Ordinal));
        }

        (await world.SnapshotAsync()).ShouldBe(before);
    }

    private static async Task AssertManifestRefusedAsync(
        CaseRegistrationWorld world,
        HttpClient bearer,
        string commit,
        (string Path, string Content)[] files,
        string manifest,
        (string Path, string Reason) expected)
    {
        var answer = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(commit, files, manifest));

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, manifest);
        answer.ErrorCode.ShouldBe("request_invalid");
        CaseRegistrationWorld.Details(answer).ShouldContain(expected);
    }

    [Fact]
    public async Task Push_SuiteWithASecretShapedSlug_422SecretValueRejected_PerItem_AndWritesNothing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var before = await world.SnapshotAsync();
        const string secretSlug = "0123456789abcdef0123456789abcdef";
        var manifest = "version: 1\nsuites:\n"
            + "  - slug: smoke\n    name: One\n    members:\n      - evidgate.id: " + IdA + "\n        ref: m0\n"
            + "  - slug: " + secretSlug + "\n    name: Two\n    members:\n      - evidgate.id: " + IdA + "\n        ref: m0\n";

        var answer = await world.PushAsync(bearer, null,
            CaseRegistrationWorld.Body(Commit1, [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA))], manifest));

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("secret_value_rejected");
        CaseRegistrationWorld.Details(answer).ShouldContain(("/suites/1/slug", "secret_value"));
        answer.Body.GetRawText().ShouldNotContain(secretSlug, Case.Insensitive);
        (await world.SnapshotAsync()).ShouldBe(before);
    }
}
