namespace Evidgate.BuildingBlocks.ObjectStorage;

/// <summary>
/// <see cref="IObjectStorage.GetAsync"/> refused an object longer than the cap the caller stated, because a truncated
/// read is a different document. It is the only condition that read reports this way, so a caller can tell "this
/// object is too big, retrying cannot change that" from a host fault (a disposed store, a bad argument) by type.
/// It derives from <see cref="InvalidOperationException"/> so a caller written before this type existed still sees
/// the same failure. The message names the cap and never the key (00 §5.7 S3).
/// </summary>
public sealed class ObjectTooLargeException : InvalidOperationException
{
    /// <summary>Creates the refusal for an object longer than <paramref name="maxBytes"/>.</summary>
    /// <param name="maxBytes">The cap the caller stated.</param>
    public ObjectTooLargeException(long maxBytes)
        : base($"the stored object is larger than the {maxBytes}-byte cap the caller stated")
    {
        MaxBytes = maxBytes;
    }

    /// <summary>The cap the caller stated, in bytes.</summary>
    public long MaxBytes { get; }
}
