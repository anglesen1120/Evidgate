using System.IO.Compression;
using System.Text;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Evidence.Infrastructure.Parsing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// PDF filter chains: every decode charges one per-document budget; Flate bombs in single, nested or ASCII85-wrapped
/// chains and LZW streams are refused with small allocation, while a legitimate ASCII85 + Flate text stream extracts.
/// </summary>
public sealed class AuthoringIntakePdfFlateTests
{
    private static readonly DocumentTextExtractor Extractor = new(new ParsingService());
    private static readonly byte[] FlateBomb = CompressZeros(128 * 1024 * 1024);

    [Fact]
    public void Pdf_FlateBomb_RefusedByDecodeBudget_WithoutInflatingIt()
    {
        var pdf = PdfWithContent(FlateBomb, "/FlateDecode");

        AssertRefusedWithoutAllocating(pdf);
    }

    [Fact]
    public void Pdf_Ascii85FlateBomb_RefusedByDecodeBudget_WithoutInflatingIt()
    {
        var pdf = PdfWithContent(Ascii85Encode(FlateBomb), "[/ASCII85Decode /FlateDecode]");

        AssertRefusedWithoutAllocating(pdf);
    }

    [Fact]
    public void Pdf_NestedFlateBomb_RefusedByDecodeBudget_WithoutInflatingIt()
    {
        var pdf = PdfWithContent(Compress(FlateBomb), "[/FlateDecode /FlateDecode]");

        AssertRefusedWithoutAllocating(pdf);
    }

    [Fact]
    public void Pdf_RawDeflateBomb_RefusedByDecodeBudget_WithoutInflatingIt()
    {
        var pdf = PdfWithContent(DeflateZerosWithHeaderPrefix(128 * 1024 * 1024), "/FlateDecode");

        AssertRefusedWithoutAllocating(pdf);
    }

    [Fact]
    public void Pdf_LzwStream_RefusedByFilterProvider_WithoutDecoding()
    {
        var body = Encoding.ASCII.GetBytes("BT /F1 12 Tf 72 700 Td (lzw) Tj ET");
        var pdf = PdfWithContent(body, "/LZWDecode");

        AssertRefusedWithoutAllocating(pdf);
    }

    [Fact]
    public void Pdf_SmallFlateContentStream_IsExtracted()
    {
        var compressed = Compress(Encoding.ASCII.GetBytes("BT /F1 12 Tf 72 700 Td (Hello flate) Tj ET"));
        var pdf = PdfWithContent(compressed, "/FlateDecode");

        var outcome = Extractor.TryExtract(pdf, "pdf", DocumentTextExtractor.PdfMediaType, IntakeCaps.Default, CancellationToken.None);

        outcome.Succeeded.ShouldBeTrue(outcome.FailureCode);
        outcome.Text.ShouldBe("Hello flate");
    }

    [Fact]
    public void Pdf_Ascii85FlateText_IsExtracted()
    {
        var text = Encoding.ASCII.GetBytes("BT /F1 12 Tf 72 700 Td (Hello chain) Tj ET");
        var pdf = PdfWithContent(Ascii85Encode(Compress(text)), "[/ASCII85Decode /FlateDecode]");

        var outcome = Extractor.TryExtract(pdf, "pdf", DocumentTextExtractor.PdfMediaType, IntakeCaps.Default, CancellationToken.None);

        outcome.Succeeded.ShouldBeTrue(outcome.FailureCode);
        outcome.Text.ShouldBe("Hello chain");
    }

    private static void AssertRefusedWithoutAllocating(byte[] pdf)
    {
        // PdfPig loads its static font tables (tens of MB) on first use; that one-time cost is not what is measured.
        var warm = PdfWithContent(Compress(Encoding.ASCII.GetBytes("BT /F1 12 Tf 72 700 Td (warm) Tj ET")), "/FlateDecode");
        using var warmContent = new MemoryStream(warm);
        Extractor.TryExtract(warmContent, "pdf", DocumentTextExtractor.PdfMediaType, IntakeCaps.Default, CancellationToken.None)
            .Succeeded.ShouldBeTrue();

        using var content = new MemoryStream(pdf);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var outcome = Extractor.TryExtract(content, "pdf", DocumentTextExtractor.PdfMediaType, IntakeCaps.Default, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        outcome.Succeeded.ShouldBeFalse();
        outcome.Text.ShouldBeNull();
        outcome.FailureCode.ShouldBe(IntakeFailureCode.ArchiveLimitExceeded);
        allocated.ShouldBeLessThan(8L * 1024 * 1024, "the inflated size is never allocated");
    }

    private static byte[] CompressZeros(int totalBytes) => CompressZeros(totalBytes, useDeflate: false);

    private static byte[] DeflateZerosWithHeaderPrefix(int totalBytes)
    {
        var raw = CompressZeros(totalBytes, useDeflate: true);
        var prefixed = new byte[raw.Length + 2];
        prefixed[0] = 0x78;
        prefixed[1] = 0x01;
        raw.CopyTo(prefixed, 2);
        return prefixed;
    }

    private static byte[] CompressZeros(int totalBytes, bool useDeflate)
    {
        using var output = new MemoryStream();

        using (Stream compressor = useDeflate
            ? new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true)
            : new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var zeros = new byte[8192];

            for (var written = 0; written < totalBytes; written += zeros.Length)
            {
                compressor.Write(zeros, 0, Math.Min(zeros.Length, totalBytes - written));
            }
        }

        return output.ToArray();
    }

    private static byte[] Compress(byte[] plain)
    {
        using var output = new MemoryStream();

        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(plain);
        }

        return output.ToArray();
    }

    private static byte[] Ascii85Encode(byte[] data)
    {
        using var output = new MemoryStream();
        var full = data.Length / 4 * 4;

        for (var index = 0; index < full; index += 4)
        {
            var value = ((uint)data[index] << 24) | ((uint)data[index + 1] << 16) | ((uint)data[index + 2] << 8) | data[index + 3];
            WriteAscii85Block(output, value, 5);
        }

        var remaining = data.Length - full;

        if (remaining > 0)
        {
            uint value = 0;

            for (var offset = 0; offset < 4; offset++)
            {
                value = (value << 8) | (offset < remaining ? data[full + offset] : 0u);
            }

            WriteAscii85Block(output, value, remaining + 1);
        }

        output.WriteByte((byte)'~');
        output.WriteByte((byte)'>');
        return output.ToArray();
    }

    private static void WriteAscii85Block(Stream output, uint value, int count)
    {
        Span<byte> chars = stackalloc byte[5];

        for (var index = 4; index >= 0; index--)
        {
            chars[index] = (byte)((value % 85) + 33);
            value /= 85;
        }

        output.Write(chars[..count]);
    }

    private static byte[] PdfWithContent(byte[] content, string filter)
    {
        var objects = new List<byte[]>
        {
            Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [4 0 R] /Count 1 >>"),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
            Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents 5 0 R >>"),
            Concat(
                Encoding.ASCII.GetBytes($"<< /Length {content.Length} /Filter {filter} >>\nstream\n"),
                content,
                Encoding.ASCII.GetBytes("\nendstream")),
        };

        using var file = new MemoryStream();
        WriteAscii(file, "%PDF-1.7\n");
        var offsets = new List<long>();

        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(file.Position);
            WriteAscii(file, $"{index + 1} 0 obj\n");
            file.Write(objects[index]);
            WriteAscii(file, "\nendobj\n");
        }

        var xref = file.Position;
        WriteAscii(file, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");

        foreach (var offset in offsets)
        {
            WriteAscii(file, $"{offset:D10} 00000 n \n");
        }

        WriteAscii(file, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        return file.ToArray();
    }

    private static byte[] Concat(params byte[][] parts)
    {
        using var joined = new MemoryStream();

        foreach (var part in parts)
        {
            joined.Write(part);
        }

        return joined.ToArray();
    }

    private static void WriteAscii(Stream stream, string text) => stream.Write(Encoding.ASCII.GetBytes(text));
}
