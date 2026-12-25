// The failures a sweep must not read as success or absence: a store that cannot be reached answers with the typed
// exception, and a delete against a bucket that does not exist is refused. Against the real SeaweedFS container.
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace ObjectStorage.IntegrationTests;

[Collection(SeaweedFsCollectionDefinition.Name)]
[Trait("Category", "Docker")]
public sealed class S3ObjectStorageFailureTests(SeaweedFsFixture fixture)
{
    private readonly SeaweedFsFixture _fixture = fixture;

    [Fact]
    public async Task Delete_InAMissingBucket_IsRefused()
    {
        using var adapter = Adapter(_fixture.Target.ServiceUrl, $"absent-{Guid.NewGuid():N}");

        var refusal = await Should.ThrowAsync<ObjectStorageException>(
            () => adapter.DeleteAsync("org/some/key", CancellationToken.None));

        refusal.Message.ShouldNotContain("org/some/key");
    }

    [Theory]
    [InlineData("head")]
    [InlineData("get")]
    [InlineData("delete")]
    [InlineData("list")]
    public async Task UnreachableStore_AnswersTheTypedException(string operation)
    {
        using var adapter = Adapter("http://127.0.0.1:1", _fixture.Target.Bucket);

        var failure = await Should.ThrowAsync<ObjectStorageException>(() => operation switch
        {
            "head" => adapter.HeadAsync("org/some/key", CancellationToken.None),
            "get" => adapter.GetAsync("org/some/key", 1024, CancellationToken.None),
            "delete" => adapter.DeleteAsync("org/some/key", CancellationToken.None),
            _ => adapter.ListAsync("org/", null, 10, CancellationToken.None),
        });

        failure.Message.ShouldNotContain("127.0.0.1");
        failure.Message.ShouldNotContain("org/some/key");
    }

    private S3ObjectStorage Adapter(string endpoint, string bucket) => new(Options.Create(new ObjectStorageOptions
    {
        Endpoint = endpoint,
        Region = _fixture.Target.Region,
        Bucket = bucket,
        ForcePathStyle = _fixture.Target.ForcePathStyle,
        PresignExpirySeconds = 900,
        AccessKey = _fixture.Target.AccessKey,
        SecretKey = _fixture.Target.SecretKey,
    }));
}
