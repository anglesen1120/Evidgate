using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Healing.Application;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The strict reading of an uploaded page outline: what is accepted, what is refused and what is masked again.</summary>
public sealed class IncidentSnapshotLoaderTests
{
    private static readonly string Golden =
        Path.Combine(RepositoryPaths.RepoRoot, "fixtures", "a11y-snapshot", "v1", "a11y-snapshot.json");

    [Fact]
    public async Task Load_GoldenDocumentOfTheProducer_KeepsEveryNodeInOrder()
    {
        var content = await File.ReadAllBytesAsync(Golden, TestContext.Current.CancellationToken);
        using var expected = JsonDocument.Parse(content);
        var nodes = expected.RootElement.GetProperty("nodes").EnumerateArray().ToList();

        var read = await LoadAsync(content);

        read.Reason.ShouldBeNull();
        var page = read.Page.ShouldNotBeNull();
        page.Truncated.ShouldBe(expected.RootElement.GetProperty("truncated").GetBoolean());
        // The golden page has a frame in its snapshot.
        page.Scope.ShouldBe(IncidentSnapshotScope.Element);
        nodes.Count.ShouldBeGreaterThan(0);
        page.Nodes.Select(node => (node.Depth, node.Role, Named: node.Name is not null)).ShouldBe(nodes.Select(node =>
            (node.GetProperty("depth").GetInt32(), node.GetProperty("role").GetString()!,
                Named: node.TryGetProperty("name", out _))));
    }

    [Fact]
    public async Task Load_EveryScope_IsReturned()
    {
        foreach (var (written, read) in new[]
        {
            ("page", IncidentSnapshotScope.Page),
            ("page_at_end", IncidentSnapshotScope.PageAtEnd),
            ("element", IncidentSnapshotScope.Element),
        })
        {
            var loaded = await LoadAsync(Document("""{"depth":0,"role":"main"}""", scope: written));

            loaded.Page.ShouldNotBeNull().Scope.ShouldBe(read, written);
        }
    }

    [Fact]
    public async Task Load_EveryAttribute_IsMapped()
    {
        var read = await LoadAsync(Document(
            """{"depth":0,"role":"heading","name":"Sign in","level":2},"""
            + """{"depth":1,"role":"checkbox","checked":"mixed","pressed":true,"disabled":true},"""
            + """{"depth":1,"role":"treeitem","expanded":true,"selected":true,"checked":true}""",
            truncated: true));

        var page = read.Page.ShouldNotBeNull();
        page.Scope.ShouldBe(IncidentSnapshotScope.Page);
        page.Truncated.ShouldBeTrue();
        page.Nodes.ShouldBe(
        [
            new IncidentSnapshotNode(0, "heading", "Sign in", 2, null, null, false, false, false),
            new IncidentSnapshotNode(
                1, "checkbox", null, null, IncidentSnapshotToggle.Mixed, IncidentSnapshotToggle.On, true, false, false),
            new IncidentSnapshotNode(1, "treeitem", null, null, IncidentSnapshotToggle.On, null, false, true, true),
        ]);
    }

    [Fact]
    public async Task Load_MasksEveryNameAgain_AndDropsOneTheMaskingRefuses()
    {
        var address = "person" + "@" + "example.test";
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Concat("pass", "word=", "hunter2", "hunter2")));

        var read = await LoadAsync(Document(
            $$"""{"depth":0,"role":"link","name":"{{address}}"},"""
            + $$"""{"depth":0,"role":"button","name":"note {{encoded}}"},"""
            + $$"""{"depth":0,"role":"link","name":"{{address}}"}"""));

        var nodes = read.Page.ShouldNotBeNull().Nodes;
        nodes[0].Name.ShouldNotBeNull().ShouldNotContain(address);
        nodes[1].Name.ShouldBeNull();
        nodes[2].Name.ShouldBe(nodes[0].Name);
        read.Findings.Where(finding => finding.RuleId == "email").Sum(finding => finding.Count).ShouldBe(2);
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "not an object", "[]" },
        { "not JSON", "{\"schema_version\":1," },
        { "extra root member", """{"schema_version":1,"scope":"page","truncated":false,"nodes":[],"url":"x"}""" },
        { "extra node member", """{"schema_version":1,"scope":"page","truncated":false,"nodes":[{"depth":0,"role":"main","value":"x"}]}""" },
        { "duplicate member", """{"schema_version":1,"scope":"page","truncated":false,"truncated":true,"nodes":[]}""" },
        { "other schema version", """{"schema_version":2,"scope":"page","truncated":false,"nodes":[]}""" },
        { "no scope", """{"schema_version":1,"truncated":false,"nodes":[]}""" },
        { "unknown scope", """{"schema_version":1,"scope":"frame","truncated":false,"nodes":[]}""" },
        { "unknown role", """{"schema_version":1,"scope":"page","truncated":false,"nodes":[{"depth":0,"role":"password"}]}""" },
        { "unstorable name", """{"schema_version":1,"scope":"page","truncated":false,"nodes":[{"depth":0,"role":"main","name":"a\u0000"}]}""" },
        { "too many nodes", Nodes(5001) },
        { "nesting bomb", new string('[', 100_000) + new string(']', 100_000) },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Load_ADocumentOutsideTheContract_IsInvalid_WithNoText(string fault, string json)
    {
        var read = await LoadAsync(Encoding.UTF8.GetBytes(json));

        read.Reason.ShouldBe(IncidentSnapshotReason.Invalid, fault);
        read.Page.ShouldBeNull(fault);
        read.Findings.ShouldBeEmpty(fault);
    }

    [Fact]
    public async Task Load_TheFiveThousandNodeLimit_IsAccepted()
    {
        var read = await LoadAsync(Encoding.UTF8.GetBytes(Nodes(5000)));

        read.Page.ShouldNotBeNull().Nodes.Count.ShouldBe(5000);
    }

    [Fact]
    public async Task Load_OverTheByteCap_IsTooLarge_WhetherTheRowOrTheStoreSaysSo()
    {
        var content = Document(string.Empty);
        var declared = Row(content) with { Bytes = (256 * 1024) + 1 };
        var longer = new Stored(null, new InvalidOperationException("longer than the cap"));

        var byRow = await LoadAsync(new Stored(content), declared);
        var byStore = await LoadAsync(longer, Row(content) with { Bytes = null });

        byRow.Reason.ShouldBe(IncidentSnapshotReason.TooLarge);
        byStore.Reason.ShouldBe(IncidentSnapshotReason.TooLarge);
    }

    [Fact]
    public async Task Load_ARowOfAnotherMediaType_IsInvalid()
    {
        var content = Document(string.Empty);

        var read = await LoadAsync(new Stored(content), Row(content) with { MediaType = "text/plain" });

        read.Reason.ShouldBe(IncidentSnapshotReason.Invalid);
        read.Page.ShouldBeNull();
    }

    [Fact]
    public async Task Load_OtherBytesThanTheChecksumNames_IsADigestMismatch()
    {
        var read = await LoadAsync(new Stored(Document(string.Empty, truncated: true)), Row(Document(string.Empty)));

        read.Reason.ShouldBe(IncidentSnapshotReason.DigestMismatch);
        read.Page.ShouldBeNull();
    }

    [Fact]
    public async Task Load_NoStoredObject_IsFileUnavailable()
    {
        var read = await LoadAsync(new Stored(null), Row(Document(string.Empty)));

        read.Reason.ShouldBe(IncidentSnapshotReason.FileUnavailable);
    }

    private static byte[] Document(string nodes, bool truncated = false, string scope = "page") =>
        Encoding.UTF8.GetBytes(
            $$"""{"schema_version":1,"scope":"{{scope}}","truncated":{{(truncated ? "true" : "false")}},"nodes":[{{nodes}}]}""");

    private static string Nodes(int count) =>
        Encoding.UTF8.GetString(Document(string.Join(",", Enumerable.Repeat("""{"depth":0,"role":"main"}""", count))));

    private static SnapshotArtifact Row(byte[] content) =>
        new(
            "ready", "clean", "application/json", content.LongLength,
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content)), "pending/key");

    private static ValueTask<IncidentSnapshotRead> LoadAsync(byte[] content) =>
        LoadAsync(new Stored(content), Row(content));

    private static ValueTask<IncidentSnapshotRead> LoadAsync(Stored store, SnapshotArtifact artifact) =>
        new IncidentSnapshotLoader(store, new RedactionPipeline())
            .LoadAsync(artifact, TestContext.Current.CancellationToken);

    /// <summary>The stored object of one case, or the failure the store answers with.</summary>
    private sealed class Stored(byte[]? content, Exception? failure = null) : ISnapshotArtifactReader
    {
        public Task<SnapshotArtifact?> FindAsync(
            Guid orgId, Guid projectId, Guid artifactId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("the loader takes the metadata from its caller");

        public Task<byte[]?> FetchAsync(SnapshotArtifact artifact, long maxBytes, CancellationToken cancellationToken) =>
            failure is null ? Task.FromResult(content) : Task.FromException<byte[]?>(failure);
    }
}
