using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Evidgate.Modules.Authoring.Application.Intake;

/// <summary>
/// Counts what a FlateDecode body inflates to without keeping the output: it mirrors PdfPig's filter by skipping the
/// two-byte zlib header and inflating raw deflate into a fixed small buffer, charging each chunk to the document budget.
/// </summary>
internal static class PdfFlateScan
{
    private const int HeaderBytes = 2;
    private const int ChunkBytes = 8192;

    /// <summary>Inflates the body as PdfPig's Flate filter does, charging every output chunk against the budget.</summary>
    /// <param name="input">The compressed stream bytes at this filter position.</param>
    /// <param name="budget">The document decode budget and deadline.</param>
    /// <returns>Bytes emitted, and whether the stream reached its end without refusal or failure.</returns>
    public static (long Emitted, bool Complete) Inflate(ReadOnlyMemory<byte> input, PdfDecodeBudget budget)
    {
        if (input.Length <= HeaderBytes)
        {
            return (0, true);
        }

        using var source = CreateSource(input);
        using var deflate = new DeflateStream(source, CompressionMode.Decompress);
        Span<byte> chunk = stackalloc byte[ChunkBytes];
        long emitted = 0;

        while (true)
        {
            budget.CheckDeadline();

            int read;
            try
            {
                read = deflate.Read(chunk);
            }
            catch (InvalidDataException)
            {
                return (emitted, false);
            }

            if (read <= 0)
            {
                return (emitted, true);
            }

            emitted += read;
            budget.Charge(read);

            if (budget.Exceeded)
            {
                return (emitted, false);
            }
        }
    }

    private static MemoryStream CreateSource(ReadOnlyMemory<byte> input)
    {
        if (MemoryMarshal.TryGetArray(input, out var segment) && segment.Array is not null)
        {
            return new MemoryStream(segment.Array, segment.Offset + HeaderBytes, segment.Count - HeaderBytes, writable: false, publiclyVisible: false);
        }

        var copy = input.Span.ToArray();
        return new MemoryStream(copy, HeaderBytes, copy.Length - HeaderBytes, writable: false, publiclyVisible: false);
    }
}
