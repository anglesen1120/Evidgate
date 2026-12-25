namespace Evidgate.BuildingBlocks.ObjectStorage;

/// <summary>
/// Reads an object as a stream, for a caller that forwards the bytes and must not hold them. Separate from
/// <see cref="IObjectStorage"/>, whose reads return whole, bounded buffers.
/// </summary>
public interface IObjectStorageStreaming
{
    /// <summary>Opens the object for one forward read.</summary>
    /// <param name="objectKey">The object to read.</param>
    /// <param name="cancellationToken">Cancels the request to the store.</param>
    /// <returns>The open object, or <c>null</c> when the store has none. The caller disposes it.</returns>
    /// <exception cref="ObjectStorageException">The store could not answer.</exception>
    Task<ObjectReadHandle?> OpenReadAsync(string objectKey, CancellationToken cancellationToken);
}

/// <summary>One open object: its stored length and a forward-only stream of its bytes.</summary>
public sealed class ObjectReadHandle : IAsyncDisposable
{
    private readonly IDisposable _owner;

    /// <summary>Wraps an open store response.</summary>
    /// <param name="content">The response body.</param>
    /// <param name="length">The length the store declared.</param>
    /// <param name="owner">What holds the connection; disposed with this object.</param>
    public ObjectReadHandle(Stream content, long length, IDisposable owner)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(owner);

        Content = content;
        Length = length;
        _owner = owner;
    }

    /// <summary>The object's bytes.</summary>
    public Stream Content { get; }

    /// <summary>The object's length in bytes, as the store declared it.</summary>
    public long Length { get; }

    /// <summary>Releases the store connection.</summary>
    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync().ConfigureAwait(false);
        _owner.Dispose();
    }
}
