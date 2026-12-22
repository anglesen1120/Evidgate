// The sweeper's listing of S3ObjectStorage: prefix-scoped in byte order, paged by startAfter with HasMore, and
// refusing any prefix that does not end in '/'. Against the real SeaweedFS container.
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace ObjectStorage.IntegrationTests;

[Collection(SeaweedFsCollectionDefinition.Name)]
[Trait("Category", "Docker")]
public sealed class S3ObjectStorageListingTests(SeaweedFsFixture fixture) : IDisposable
{
    private static readonly string[] PageNames = ["k1", "k2", "k3", "k4", "k5"];
    private readonly SeaweedFsFixture _fixture = fixture;

    private readonly HttpClient _http = new();

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task List_WithPrefix_ReturnsOnlyKeysUnderIt()
    {
        var root = Root();
        var prefix = root + "a/";
        var sibling = root + "ab/";
        var inside = new[] { prefix + "1", prefix + "2", prefix + "3" };
        foreach (var key in inside.Append(sibling + "1"))
        {
            await PutAsync(key, "body"u8.ToArray());
        }

        using var adapter = Adapter();

        var page = await adapter.ListAsync(prefix, null, 1000, CancellationToken.None);

        page.Objects.Select(listed => listed.Key).ShouldBe(inside);
        page.HasMore.ShouldBeFalse();
        page.Objects.ShouldAllBe(listed => listed.LastModified > DateTimeOffset.UtcNow.AddMinutes(-10)
            && listed.LastModified < DateTimeOffset.UtcNow.AddMinutes(10));
    }

    [Fact]
    public async Task List_PagesInByteOrderAfterStartAfter_UntilHasMoreIsFalse()
    {
        var prefix = Root() + "page/";
        var keys = PageNames.Select(name => prefix + name).ToList();
        foreach (var key in keys)
        {
            await PutAsync(key, "body"u8.ToArray());
        }

        using var adapter = Adapter();
        var seen = new List<string>();

        var first = await adapter.ListAsync(prefix, null, 2, CancellationToken.None);
        first.Objects.Count.ShouldBe(2);
        first.HasMore.ShouldBeTrue();
        seen.AddRange(first.Objects.Select(listed => listed.Key));

        var second = await adapter.ListAsync(prefix, first.Objects[^1].Key, 2, CancellationToken.None);
        second.Objects.Count.ShouldBe(2);
        second.HasMore.ShouldBeTrue();
        seen.AddRange(second.Objects.Select(listed => listed.Key));

        var third = await adapter.ListAsync(prefix, second.Objects[^1].Key, 2, CancellationToken.None);
        third.Objects.Count.ShouldBe(1);
        third.HasMore.ShouldBeFalse();
        seen.AddRange(third.Objects.Select(listed => listed.Key));

        seen.ShouldBe(keys);
    }

    [Fact]
    public async Task List_AtTheEnd_ReturnsNoObjectsAndHasMoreFalse()
    {
        var prefix = Root() + "end/";
        var key = prefix + "only";
        await PutAsync(key, "body"u8.ToArray());

        using var adapter = Adapter();

        var page = await adapter.ListAsync(prefix, key, 10, CancellationToken.None);

        page.Objects.ShouldBeEmpty();
        page.HasMore.ShouldBeFalse();
    }

    [Theory]
    [InlineData("org/abc")]
    [InlineData("org")]
    [InlineData("")]
    public async Task List_PrefixWithoutTrailingSlash_IsRefusedBeforeAnyRequest(string prefix)
    {
        using var adapter = Adapter();

        await Should.ThrowAsync<ArgumentException>(
            () => adapter.ListAsync(prefix, null, 10, CancellationToken.None));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public async Task List_MaxKeysOutsideOneToAThousand_IsRefusedBeforeAnyRequest(int maxKeys)
    {
        using var adapter = Adapter();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(
            () => adapter.ListAsync(Root() + "ok/", null, maxKeys, CancellationToken.None));
    }

    private static string Root() => $"list-{Guid.NewGuid():N}/";

    private S3ObjectStorage Adapter() => new(Options.Create(new ObjectStorageOptions
    {
        Endpoint = _fixture.Target.ServiceUrl,
        Region = _fixture.Target.Region,
        Bucket = _fixture.Target.Bucket,
        ForcePathStyle = _fixture.Target.ForcePathStyle,
        PresignExpirySeconds = 900,
        AccessKey = _fixture.Target.AccessKey,
        SecretKey = _fixture.Target.SecretKey,
    }));

    /// <summary>Seeds one object at <paramref name="key"/>: a signed PUT to a fresh staging key, then the promotion copy.</summary>
    private async Task PutAsync(string key, byte[] body)
    {
        using var adapter = Adapter();
        var staging = $"pending/{Guid.NewGuid():D}/{Guid.NewGuid():D}";
        var presigned = adapter.PresignPut(new PresignPutRequest(
            staging, body.LongLength, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body))));
        using var message = new HttpRequestMessage(HttpMethod.Put, presigned.Url)
        {
            Content = new ByteArrayContent(body),
        };
        foreach (var (name, value) in presigned.RequiredHeaders)
        {
            if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            message.Content.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await _http.SendAsync(message);
        response.IsSuccessStatusCode.ShouldBeTrue($"the signed PUT of {staging} must be accepted");
        await adapter.CopyAsync(staging, key, CancellationToken.None);
    }
}
