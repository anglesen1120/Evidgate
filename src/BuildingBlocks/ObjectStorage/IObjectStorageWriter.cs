namespace Evidgate.BuildingBlocks.ObjectStorage;

/// <summary>
/// A server-side write of a small object the server itself produced. Separate from <see cref="IObjectStorage"/>
/// because every other object arrives through a presigned client upload, and because only the few server producers
/// of such files may resolve this.
/// </summary>
public interface IObjectStorageWriter
{
    /// <summary>
    /// Writes <paramref name="bytes"/> under a final key, replacing an object already there. The store is told the
    /// SHA-256 of the bytes and refuses them when they differ. A refused or failed call throws
    /// <see cref="ObjectStorageException"/>, which never names the key.
    /// </summary>
    /// <param name="objectKey">A plain relative final key; a <c>pending/</c> staging key is refused.</param>
    /// <param name="bytes">The content; at most <see cref="ObjectStorageLimits.MaxObjectBytes"/>.</param>
    /// <param name="contentType">The media type stored with the object.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task PutAsync(string objectKey, ReadOnlyMemory<byte> bytes, string contentType, CancellationToken cancellationToken);
}
