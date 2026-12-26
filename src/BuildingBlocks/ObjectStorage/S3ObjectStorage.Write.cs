using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3.Model;

namespace Evidgate.BuildingBlocks.ObjectStorage;

internal sealed partial class S3ObjectStorage : IObjectStorageWriter
{
    /// <inheritdoc />
    public async Task PutAsync(
        string objectKey,
        ReadOnlyMemory<byte> bytes,
        string contentType,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateFinalKey(objectKey, nameof(objectKey));
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes.Length, MaxObjectBytes, nameof(bytes));

        var segment = MemoryMarshal.TryGetArray(bytes, out var backing) ? backing : new ArraySegment<byte>(bytes.ToArray());
        using var content = new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false);
        var request = new PutObjectRequest
        {
            BucketName = _options.Value.Bucket,
            Key = objectKey,
            InputStream = content,
            ContentType = contentType,
            // Only the header set below is sent, as on the presigned upload: no second SDK-generated checksum.
            DisableDefaultChecksumValidation = true,
        };
        request.Headers[ChecksumHeaderName] = Convert.ToBase64String(SHA256.HashData(bytes.Span));

        try
        {
            await _client.Value.PutObjectAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonServiceException exception)
        {
            throw StorageFailure("put", exception);
        }
        catch (AmazonClientException exception)
        {
            throw StorageFailure("put", exception);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            throw StorageFailure("put", exception);
        }
    }
}
