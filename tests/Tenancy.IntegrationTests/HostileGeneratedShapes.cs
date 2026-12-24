using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The generated memory and nesting shapes the real child is driven with: token-dense JSON, attribute-heavy XML and
/// nested archives. They are never committed because their size is the attack, like <c>zipbomb.zip</c> and
/// <c>oversized.bin</c>. Each builder writes deterministically into the class fixture's temp directory.
/// </summary>
internal static class HostileGeneratedShapes
{
    internal const string DenseJsonFile = "dense_json.json";
    internal const string DenseAttributesFile = "dense_attributes.xml";
    internal const string HugeAttributesFile = "huge_attributes.xml";
    internal const string SlowAttributesFile = "slow_attributes.xml";
    internal const string NestedArchiveFile = "nested_archive.zip";
    internal const string LargeNestedArchiveFile = "large_nested_archive.zip";
    internal const string DeepNestingFile = "deep_nesting.xml";

    /// <summary>The token-dense JSON target: past the measured 20 MiB stream and into the 24 MiB OOM point.</summary>
    internal const long DenseJsonBytes = 24L * 1024 * 1024;

    /// <summary>Past the 512 MiB heap ceiling: 1.4M empty attributes on one element still parse, 3M do not.</summary>
    internal const int DenseAttributeCount = 3_000_000;

    /// <summary>Past the heap ceiling with short values: 800k such attributes still parse, 1.6M do not.</summary>
    internal const int HugeAttributeCount = 1_600_000;

    internal const int HugeAttributeValueLength = 16;

    /// <summary>Takes seconds to parse, so a backlog of these outlasts another org's small report.</summary>
    internal const int SlowAttributeCount = 600_000;

    /// <summary>More than <c>ParsingLimits.MaxDepth</c> nested elements, so the XML profile refuses by depth.</summary>
    internal const int DeepNestingDepth = 70;

    /// <summary>Three nested archives inside the outer one, so the walk passes <c>ParsingLimits.MaxNesting</c>.</summary>
    internal const int NestedArchiveLevels = 3;

    /// <summary>The stored leaf of the large nested archive: big enough that a worker buffering it would show.</summary>
    internal const int LargeLeafBytes = 48 * 1024 * 1024;

    /// <summary>Writes every generated shape into <paramref name="directory"/>.</summary>
    /// <param name="directory">The fixture's temp directory.</param>
    internal static void WriteAll(string directory)
    {
        WriteDenseJson(Path.Combine(directory, DenseJsonFile));
        WriteAttributes(Path.Combine(directory, DenseAttributesFile), DenseAttributeCount, valueLength: 0);
        WriteAttributes(Path.Combine(directory, HugeAttributesFile), HugeAttributeCount, HugeAttributeValueLength);
        WriteAttributes(Path.Combine(directory, SlowAttributesFile), SlowAttributeCount, valueLength: 0);
        File.WriteAllBytes(Path.Combine(directory, NestedArchiveFile), BuildNestedArchive());
        using (var large = File.Create(Path.Combine(directory, LargeNestedArchiveFile)))
        {
            WriteNestedArchive(large, NestedArchiveLevels, LargeLeafBytes);
        }
        File.WriteAllBytes(Path.Combine(directory, DeepNestingFile), BuildDeepNesting());
    }

    /// <summary>Writes a token-dense JSON array (<c>[0,0,...]</c>) with no whitespace, streamed in chunks.</summary>
    /// <param name="path">The output path.</param>
    internal static void WriteDenseJson(string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024);
        stream.WriteByte((byte)'[');
        stream.WriteByte((byte)'0');

        var pairs = DenseJsonBytes / 2;
        var chunk = new byte[64 * 1024];
        for (var index = 0; index < chunk.Length; index += 2)
        {
            chunk[index] = (byte)',';
            chunk[index + 1] = (byte)'0';
        }

        long remaining = pairs;
        while (remaining > 0)
        {
            var current = (int)Math.Min(remaining, chunk.Length / 2) * 2;
            stream.Write(chunk.AsSpan(0, current));
            remaining -= current / 2;
        }

        stream.WriteByte((byte)']');
    }

    /// <summary>
    /// Writes one root element carrying <paramref name="count"/> attributes with deterministic names. A zero
    /// <paramref name="valueLength"/> writes empty values; a positive one pads every value to that length.
    /// </summary>
    /// <param name="path">The output path.</param>
    /// <param name="count">How many attributes the root carries.</param>
    /// <param name="valueLength">The length of each attribute value, or zero for an empty value.</param>
    internal static void WriteAttributes(string path, int count, int valueLength)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024);
        WriteAttributes(stream, count, valueLength);
    }

    /// <summary>Builds one attribute-heavy XML document in memory for a test that seeds several artifacts.</summary>
    /// <param name="count">How many attributes the root carries.</param>
    /// <returns>The UTF-8 XML bytes.</returns>
    internal static byte[] BuildAttributes(int count)
    {
        using var output = new MemoryStream();
        WriteAttributes(output, count, valueLength: 0);
        return output.ToArray();
    }

    private static void WriteAttributes(Stream stream, int count, int valueLength)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 64 * 1024, leaveOpen: true);
        writer.Write("<r");
        var value = valueLength > 0 ? new string('x', valueLength) : string.Empty;
        var buffer = new StringBuilder(64 * 1024);

        for (var index = 0; index < count; index++)
        {
            buffer.Append(" a").Append(index.ToString("D7", CultureInfo.InvariantCulture)).Append("=\"");
            if (valueLength > 0)
            {
                buffer.Append(value);
            }

            buffer.Append('"');
            if (buffer.Length >= 32 * 1024)
            {
                writer.Write(buffer);
                buffer.Clear();
            }
        }

        writer.Write(buffer);
        writer.Write("/>");
        writer.Flush();
    }

    /// <summary>Builds the nested archive shape: three archives inside the outer one, ending in a text entry.</summary>
    /// <returns>The deterministic zip bytes.</returns>
    internal static byte[] BuildNestedArchive()
    {
        using var output = new MemoryStream();
        WriteNestedArchive(output, NestedArchiveLevels, leafBytes: 1);
        return output.ToArray();
    }

    /// <summary>Builds a document nested past <c>ParsingLimits.MaxDepth</c>.</summary>
    /// <returns>The UTF-8 XML bytes.</returns>
    internal static byte[] BuildDeepNesting()
    {
        var builder = new StringBuilder(DeepNestingDepth * 8);
        for (var index = 0; index < DeepNestingDepth; index++)
        {
            builder.Append("<a>");
        }

        builder.Append('x');
        for (var index = 0; index < DeepNestingDepth; index++)
        {
            builder.Append("</a>");
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static void WriteNestedArchive(Stream destination, int levels, int leafBytes)
    {
        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var entryName = levels == 0 ? "leaf.txt" : $"level{levels}.zip";
        var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
        entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var entryStream = entry.Open();

        if (levels == 0)
        {
            var chunk = new byte[Math.Min(leafBytes, 64 * 1024)];
            chunk.AsSpan().Fill((byte)'x');
            for (var left = leafBytes; left > 0; left -= chunk.Length)
            {
                entryStream.Write(chunk.AsSpan(0, Math.Min(left, chunk.Length)));
            }

            return;
        }

        WriteNestedArchive(entryStream, levels - 1, leafBytes);
    }
}
