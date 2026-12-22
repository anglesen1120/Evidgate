using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>What a block of a Jira description is, as far as finding the acceptance-criteria section needs.</summary>
internal enum AdfBlockKind { Heading, BoldLine, Paragraph, ListItem }

/// <summary>One block of plain text; <see cref="Text"/> is not yet normalised.</summary>
internal readonly record struct AdfBlock(AdfBlockKind Kind, string Text);

/// <summary>
/// Flattens Atlassian Document Format (or a plain/wiki string) into plain-text blocks. Only text survives: media, cards,
/// embeds and link targets are dropped, so nothing in a description can name a URL to fetch.
/// </summary>
internal static partial class JiraAdf
{
    private const int MaxDepth = 32;
    private const int MaxNodes = 50_000;

    /// <summary>The blocks of a description or custom-field value: an ADF document, a string, or nothing.</summary>
    /// <param name="value">The JSON value of the field.</param>
    internal static IReadOnlyList<AdfBlock> Blocks(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => new Walker().Document(value),
        JsonValueKind.String => FromText(value.GetString() ?? string.Empty),
        _ => [],
    };

    /// <summary>Splits a plain or wiki/Markdown-flavoured string into blocks, line by line.</summary>
    /// <param name="text">The field text.</param>
    internal static IReadOnlyList<AdfBlock> FromText(string text)
    {
        var blocks = new List<AdfBlock>();
        var paragraph = new StringBuilder();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                Flush(blocks, paragraph);
            }
            else if (HeadingLine().Match(line) is { Success: true } heading)
            {
                Flush(blocks, paragraph);
                blocks.Add(new AdfBlock(AdfBlockKind.Heading, heading.Groups[1].Value));
            }
            else if (BoldOnlyLine().Match(line) is { Success: true } bold)
            {
                Flush(blocks, paragraph);
                blocks.Add(new AdfBlock(AdfBlockKind.BoldLine, bold.Groups["t"].Value));
            }
            else if (ListLine().Match(line) is { Success: true } item)
            {
                Flush(blocks, paragraph);
                blocks.Add(new AdfBlock(AdfBlockKind.ListItem, item.Groups[1].Value));
            }
            else
            {
                paragraph.Append(paragraph.Length == 0 ? string.Empty : "\n").Append(line);
            }
        }

        Flush(blocks, paragraph);
        return blocks;
    }

    private static void Flush(List<AdfBlock> blocks, StringBuilder paragraph)
    {
        if (paragraph.Length > 0)
        {
            blocks.Add(new AdfBlock(AdfBlockKind.Paragraph, paragraph.ToString()));
            paragraph.Clear();
        }
    }

    private static bool TryGet(JsonElement node, string name, out JsonElement value)
    {
        value = default;
        return node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out value);
    }

    private static string? TextOf(JsonElement node, string name) =>
        TryGet(node, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<JsonElement> Children(JsonElement node)
    {
        if (TryGet(node, "content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in content.EnumerateArray())
            {
                if (child.ValueKind == JsonValueKind.Object)
                {
                    yield return child;
                }
            }
        }
    }

    [GeneratedRegex(@"\A(?:h[1-6]\.|#{1,6})\s+(\S.*)\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"\A(?:\*\*(?<t>[^*]+)\*\*|\*(?<t>[^*\s][^*]*)\*|__(?<t>[^_]+)__):?\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex BoldOnlyLine();

    [GeneratedRegex(@"\A(?:[-*\u2022]|\d{1,3}[.)])\s+(\S.*)\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex ListLine();

    // One walk per document: the node budget is per walker so a hostile tree stops at a fixed amount of work.
    private sealed class Walker
    {
        private readonly List<AdfBlock> _blocks = [];
        private int _nodes;

        public List<AdfBlock> Document(JsonElement root)
        {
            Block(root, 0);
            return _blocks;
        }

        private bool Spend(int depth) => depth <= MaxDepth && ++_nodes <= MaxNodes;

        private void Block(JsonElement node, int depth)
        {
            if (!Spend(depth))
            {
                return;
            }

            switch (TextOf(node, "type"))
            {
                case "paragraph":
                    _blocks.Add(new AdfBlock(IsBoldOnly(node) ? AdfBlockKind.BoldLine : AdfBlockKind.Paragraph, Inline(node, depth + 1)));
                    break;
                case "heading":
                    _blocks.Add(new AdfBlock(AdfBlockKind.Heading, Inline(node, depth + 1)));
                    break;
                case "codeBlock":
                    _blocks.Add(new AdfBlock(AdfBlockKind.Paragraph, Inline(node, depth + 1)));
                    break;
                case "bulletList" or "orderedList":
                    foreach (var item in Children(node))
                    {
                        ListItem(item, depth + 1);
                    }

                    break;
                default:
                    foreach (var child in Children(node))
                    {
                        Block(child, depth + 1);
                    }

                    break;
            }
        }

        private void ListItem(JsonElement item, int depth)
        {
            if (!Spend(depth))
            {
                return;
            }

            var parts = new List<string>();
            var nested = new List<JsonElement>();
            foreach (var child in Children(item))
            {
                if (TextOf(child, "type") is "bulletList" or "orderedList")
                {
                    nested.Add(child);
                }
                else if (Inline(child, depth + 1) is { Length: > 0 } text)
                {
                    parts.Add(text);
                }
            }

            if (parts.Count > 0)
            {
                _blocks.Add(new AdfBlock(AdfBlockKind.ListItem, string.Join(' ', parts)));
            }

            foreach (var list in nested)
            {
                Block(list, depth + 1);
            }
        }

        private string Inline(JsonElement node, int depth)
        {
            var builder = new StringBuilder();
            Append(node, builder, depth);
            return builder.ToString();
        }

        private void Append(JsonElement node, StringBuilder builder, int depth)
        {
            if (!Spend(depth))
            {
                return;
            }

            switch (TextOf(node, "type"))
            {
                case "text":
                    builder.Append(TextOf(node, "text"));
                    break;
                case "hardBreak":
                    builder.Append('\n');
                    break;
                case "mention" or "status" or "emoji":
                    builder.Append(AttrText(node));
                    break;
                case "media" or "mediaSingle" or "mediaGroup" or "mediaInline" or "inlineCard" or "blockCard" or "embedCard"
                    or "extension" or "bodiedExtension" or "inlineExtension":
                    break;
                default:
                    foreach (var child in Children(node))
                    {
                        builder.Append(builder.Length > 0 && TextOf(child, "type") == "paragraph" ? " " : string.Empty);
                        Append(child, builder, depth + 1);
                    }

                    break;
            }
        }

        private static string? AttrText(JsonElement node) =>
            TryGet(node, "attrs", out var attrs) ? TextOf(attrs, "text") ?? TextOf(attrs, "shortName") : null;

        // A paragraph that is one bold run stands in for a heading, as people write "Acceptance criteria" in bold.
        private static bool IsBoldOnly(JsonElement paragraph)
        {
            var any = false;
            foreach (var child in Children(paragraph))
            {
                if (TextOf(child, "type") != "text" || !HasStrongMark(child))
                {
                    return false;
                }

                any = true;
            }

            return any;
        }

        private static bool HasStrongMark(JsonElement text)
        {
            if (!TryGet(text, "marks", out var marks) || marks.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var mark in marks.EnumerateArray())
            {
                if (TextOf(mark, "type") == "strong")
                {
                    return true;
                }
            }

            return false;
        }
    }
}
