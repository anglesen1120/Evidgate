using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Evidence.Infrastructure.Parsing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The bound of the document read is decided from a seekable stream's length before any byte is read or allocated.</summary>
public sealed class AuthoringIntakeReadBoundedTests
{
    [Fact]
    public void ReadBounded_SeekableOverCap_RefusesBeforeAnyReadOrAllocation()
    {
        var extractor = new DocumentTextExtractor(new ParsingService());
        var caps = IntakeCaps.Default with { MaxDocumentBytes = 16 };
        using var content = new LongThrowingStream(64L * 1024 * 1024);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var outcome = extractor.TryExtract(content, "pdf", DocumentTextExtractor.PdfMediaType, caps, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        outcome.Succeeded.ShouldBeFalse();
        outcome.Text.ShouldBeNull();
        outcome.FailureCode.ShouldBe(IntakeFailureCode.ArchiveLimitExceeded);
        content.Reads.ShouldBe(0);
        allocated.ShouldBeLessThan(1024L * 1024, "the declared length is refused before any buffer is allocated");
    }

    [Fact]
    public void ReadBounded_SeekableAtCap_Extracts()
    {
        var pdf = AuthoringExtractionFixtures.Pdf(["x"]);
        using var content = new MemoryStream(pdf);
        var caps = IntakeCaps.Default with { MaxDocumentBytes = pdf.Length };

        var outcome = new DocumentTextExtractor(new ParsingService())
            .TryExtract(content, "pdf", DocumentTextExtractor.PdfMediaType, caps, CancellationToken.None);

        outcome.Succeeded.ShouldBeTrue(outcome.FailureCode);
        outcome.Text.ShouldBe("x");
    }

    /// <summary>A seekable source with a declared length over the cap whose read is a defect: reading it would fail the refusal code.</summary>
    private sealed class LongThrowingStream(long length) : Stream
    {
        public int Reads { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            throw new InvalidOperationException("read before the cap check");
        }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            throw new InvalidOperationException("read before the cap check");
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => Position + offset,
                _ => Length + offset,
            };

            return Position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
