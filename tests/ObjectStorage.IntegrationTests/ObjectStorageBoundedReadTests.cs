using System.Text;
using Evidgate.BuildingBlocks.ObjectStorage;
using Shouldly;
using Xunit;

namespace ObjectStorage.IntegrationTests;

/// <summary>
/// <see cref="S3ObjectStorage.ReadBoundedAsync"/> over scripted streams: the range read is the store's usual path,
/// but a store that sends a body shorter than it declared, one
/// that pads past its declaration, or one that declares no length at all must still be read exactly and bounded by
/// the cap. Each branch is exercised with a stream double so the bytes and the cap are independent of any store.
/// </summary>
public sealed class ObjectStorageBoundedReadTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A body shorter than its declared length comes back as the body that arrived, never filled or thrown.</summary>
    [Fact]
    public async Task ShortBody_DeclaredLongerThanTheStream_ReturnsTheBytesThatArrived()
    {
        var stream = new ScriptedReadStream([Bytes("abc"), Bytes("de"), []]);

        var read = await S3ObjectStorage.ReadBoundedAsync(stream, maxBytes: 16, declaredLength: 8, Token);

        Encoding.ASCII.GetString(read).ShouldBe("abcde");
        stream.Disposed.ShouldBeTrue("the response body is disposed by the read");
    }

    /// <summary>An empty body declared as non-empty comes back empty, not as an uninitialized array of its declared length.</summary>
    [Fact]
    public async Task ShortBody_DeclaredNonEmptyButEmptyStream_ReturnsAnEmptyArray()
    {
        var stream = new ScriptedReadStream([[]]);

        var read = await S3ObjectStorage.ReadBoundedAsync(stream, maxBytes: 16, declaredLength: 8, Token);

        read.ShouldBeEmpty();
        stream.Disposed.ShouldBeTrue();
    }

    /// <summary>
    /// A body that sends more than it declared is read on to its real end (still under the cap): the extra bytes
    /// are kept, so a truncated object is never returned as if it were the whole one.
    /// </summary>
    [Fact]
    public async Task PaddedBody_BytesPastTheDeclaredLength_AreReturnedToo()
    {
        var stream = new ScriptedReadStream([Bytes("abcd"), Bytes("ef"), Bytes("g"), []]);

        var read = await S3ObjectStorage.ReadBoundedAsync(stream, maxBytes: 16, declaredLength: 4, Token);

        Encoding.ASCII.GetString(read).ShouldBe("abcdefg");
        stream.Disposed.ShouldBeTrue();
    }

    /// <summary>A padded body that runs past the cap is still stopped at the cap: one byte over is proof enough.</summary>
    [Fact]
    public async Task PaddedBody_LongerThanTheCap_IsBoundedAtTheCap()
    {
        var stream = new ScriptedReadStream([Bytes("abcdefgh"), Bytes("ij"), []]);

        var read = await S3ObjectStorage.ReadBoundedAsync(stream, maxBytes: 8, declaredLength: 4, Token);

        Encoding.ASCII.GetString(read).ShouldBe("abcdefgh");
        read.Length.ShouldBe(8, "the read must never return more than its cap");
        stream.Disposed.ShouldBeTrue();
    }

    /// <summary>An undeclared length is read to EOF when the body fits the cap.</summary>
    [Fact]
    public async Task UndeclaredLength_BodyWithinTheCap_ReturnsEveryByte()
    {
        var stream = new ScriptedReadStream([Bytes("ab"), Bytes("cdef"), []]);

        var read = await S3ObjectStorage.ReadBoundedAsync(stream, maxBytes: 16, declaredLength: -1, Token);

        Encoding.ASCII.GetString(read).ShouldBe("abcdef");
        stream.Disposed.ShouldBeTrue();
    }

    /// <summary>An undeclared length is still bounded: a body over the cap returns only the first cap bytes.</summary>
    [Fact]
    public async Task UndeclaredLength_BodyOverTheCap_IsBoundedAtTheCap()
    {
        var stream = new ScriptedReadStream([Bytes("0123456789"), Bytes("abcdefghij"), []]);

        var read = await S3ObjectStorage.ReadBoundedAsync(stream, maxBytes: 12, declaredLength: -1, Token);

        Encoding.ASCII.GetString(read).ShouldBe("0123456789ab");
        read.Length.ShouldBe(12, "the read must never return more than its cap");
        stream.Disposed.ShouldBeTrue();
    }

    /// <summary>
    /// A declared length above the cap uses the same bounded growth path as an undeclared one, so an oversized
    /// store answer cannot allocate its declared size first.
    /// </summary>
    [Fact]
    public async Task DeclaredLengthAboveTheCap_UsesTheBoundedPath()
    {
        var stream = new ScriptedReadStream([Bytes("0123456789"), Bytes("abcdefghij"), Bytes("KLMNOPQRST")]);

        var read = await S3ObjectStorage.ReadBoundedAsync(stream, maxBytes: 12, declaredLength: 1_000_000, Token);

        Encoding.ASCII.GetString(read).ShouldBe("0123456789ab");
        read.Length.ShouldBe(12, "the declared length is never used to allocate past the cap");
        stream.Disposed.ShouldBeTrue();
    }

    private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

    /// <summary>
    /// A stream double that answers each read with a scripted chunk (empty = end of stream) and records disposal,
    /// so the bounded read's exact consumption and its ownership of the response stream are observable.
    /// </summary>
    private sealed class ScriptedReadStream : Stream
    {
        private readonly Queue<byte[]> _chunks;

        // What a short caller buffer did not take stays for the next read, as a real body would.
        private byte[] _rest = [];

        public ScriptedReadStream(IEnumerable<byte[]> chunks) => _chunks = new Queue<byte[]>(chunks);

        public bool Disposed { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        // The bounded read is asynchronous only; a synchronous read here would be a behaviour change.
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var chunk = _rest.Length > 0 ? _rest : _chunks.Count > 0 ? _chunks.Dequeue() : [];
            var take = Math.Min(buffer.Length, chunk.Length);
            chunk.AsSpan(0, take).CopyTo(buffer.Span);
            _rest = chunk[take..];

            return ValueTask.FromResult(take);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
