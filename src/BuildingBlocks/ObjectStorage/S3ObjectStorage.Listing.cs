using Amazon.Runtime;
using Amazon.S3.Model;

namespace Evidgate.BuildingBlocks.ObjectStorage;

internal sealed partial class S3ObjectStorage : IObjectStorageListing
{
    /// <summary>The S3 page ceiling.</summary>
    private const int MaxListKeys = 1000;

    /// <inheritdoc />
    public async Task<ObjectListPage> ListAsync(
        string prefix,
        string? startAfter,
        int maxKeys,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        if (!prefix.EndsWith('/'))
        {
            throw new ArgumentException("a listing prefix ends in '/', so it cannot match a sibling", nameof(prefix));
        }

        ValidateObjectKey(prefix[..^1], nameof(prefix));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxKeys, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxKeys, MaxListKeys);

        ListObjectsV2Response response;
        try
        {
            response = await _client.Value.ListObjectsV2Async(
                new ListObjectsV2Request
                {
                    BucketName = _options.Value.Bucket,
                    Prefix = prefix,
                    StartAfter = startAfter,
                    MaxKeys = maxKeys,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonServiceException exception)
        {
            throw StorageFailure("list", exception);
        }
        catch (AmazonClientException exception)
        {
            throw StorageFailure("list", exception);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            throw StorageFailure("list", exception);
        }

        // An object with no last-modified cannot be aged, so it is dated now and never counts as old.
        var objects = (response.S3Objects ?? [])
            .Select(listed => new ListedObject(
                listed.Key,
                listed.LastModified is { } modified
                    ? new DateTimeOffset(modified.ToUniversalTime(), TimeSpan.Zero)
                    : DateTimeOffset.MaxValue))
            .ToList();

        return new ObjectListPage(objects, response.IsTruncated == true && objects.Count > 0);
    }
}
