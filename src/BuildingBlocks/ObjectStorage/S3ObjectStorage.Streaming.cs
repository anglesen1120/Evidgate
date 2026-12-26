using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace Evidgate.BuildingBlocks.ObjectStorage;

internal sealed partial class S3ObjectStorage : IObjectStorageStreaming
{
    /// <inheritdoc />
    public async Task<ObjectReadHandle?> OpenReadAsync(string objectKey, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateObjectKey(objectKey, nameof(objectKey));

        try
        {
            var response = await _client.Value.GetObjectAsync(
                new GetObjectRequest { BucketName = _options.Value.Bucket, Key = objectKey },
                cancellationToken).ConfigureAwait(false);

            // The response owns the connection, so it lives as long as the stream the caller reads.
            return new ObjectReadHandle(response.ResponseStream, response.ContentLength, response);
        }
        catch (AmazonS3Exception exception) when (IsAbsent(exception))
        {
            return null;
        }
        catch (AmazonServiceException exception)
        {
            throw StorageFailure("read-stream", exception);
        }
        catch (AmazonClientException exception)
        {
            throw StorageFailure("read-stream", exception);
        }
    }
}
