using System.Globalization;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Evidgate.Modules.Catalog.Domain;

/// <summary>The YAML text broke the plain-data rules: a syntax error, an alias, anchor, tag, duplicate key or a cap.</summary>
/// <param name="message">What was refused; never an echo of more than a short, cleaned fragment of the input.</param>
internal sealed class StrictYamlException(string message) : Exception(message);

/// <summary>
/// The one reader of customer YAML in the catalog (sidecars and suite manifests). The text is untrusted, so it is
/// parsed as <em>data</em>: the YAML event stream is turned into JSON by hand and aliases, anchors, tags, duplicate
/// keys and a second document are refused (no alias expansion, no type construction, no billion-laughs), and depth,
/// node count and scalar length are capped. The caller validates the result against its JSON schema.
/// </summary>
internal static class StrictYaml
{
    private const int MaxScalarChars = 4096;

    /// <summary>Turns <paramref name="yaml"/> into a JSON tree.</summary>
    /// <param name="yaml">The text.</param>
    /// <param name="maxDepth">Deepest nesting allowed.</param>
    /// <param name="maxNodes">Most values (scalars, sequences, mappings) allowed.</param>
    /// <returns>The root, or null for an empty stream or a null document.</returns>
    /// <exception cref="StrictYamlException">The text is not plain YAML data within the caps.</exception>
    public static JsonNode? Read(string yaml, int maxDepth, int maxNodes)
    {
        ArgumentNullException.ThrowIfNull(yaml);

        try
        {
            var parser = new Parser(new StringReader(yaml));
            var state = new BuildState(maxDepth, maxNodes);

            parser.Consume<StreamStart>();
            if (parser.Accept<StreamEnd>(out _))
            {
                return null;
            }

            parser.Consume<DocumentStart>();
            var root = Node(parser, state, 0);
            parser.Consume<DocumentEnd>();

            if (!parser.Accept<StreamEnd>(out _))
            {
                throw new StrictYamlException("more than one YAML document");
            }

            return root;
        }
        catch (YamlException exception)
        {
            throw new StrictYamlException(exception.Message);
        }
    }

    private static JsonNode? Node(Parser parser, BuildState state, int depth)
    {
        if (depth > state.MaxDepth || ++state.Nodes > state.MaxNodes)
        {
            throw new StrictYamlException("the document is too deeply nested or too large");
        }

        var current = parser.Current ?? throw new StrictYamlException("unexpected end of document");

        switch (current)
        {
            case AnchorAlias:
                throw new StrictYamlException("aliases are not allowed");
            case Scalar scalar:
                RefuseAnchorAndTag(scalar.Anchor, scalar.Tag);
                parser.MoveNext();
                return ScalarValue(scalar);
            case SequenceStart sequence:
                {
                    RefuseAnchorAndTag(sequence.Anchor, sequence.Tag);
                    parser.MoveNext();
                    var array = new JsonArray();
                    while (!parser.Accept<SequenceEnd>(out _))
                    {
                        array.Add(Node(parser, state, depth + 1));
                    }

                    parser.Consume<SequenceEnd>();
                    return array;
                }

            case MappingStart mapping:
                {
                    RefuseAnchorAndTag(mapping.Anchor, mapping.Tag);
                    parser.MoveNext();
                    var obj = new JsonObject();
                    while (!parser.Accept<MappingEnd>(out _))
                    {
                        if (parser.Current is not Scalar key)
                        {
                            throw new StrictYamlException("mapping keys must be plain text");
                        }

                        RefuseAnchorAndTag(key.Anchor, key.Tag);
                        parser.MoveNext();
                        if (obj.ContainsKey(key.Value))
                        {
                            throw new StrictYamlException("duplicate key '" + TextRules.Brief(key.Value) + "'");
                        }

                        obj[key.Value] = Node(parser, state, depth + 1);
                    }

                    parser.Consume<MappingEnd>();
                    return obj;
                }

            default:
                throw new StrictYamlException("unsupported YAML construct");
        }
    }

    private static void RefuseAnchorAndTag(AnchorName anchor, TagName tag)
    {
        if (!anchor.IsEmpty)
        {
            throw new StrictYamlException("anchors are not allowed");
        }

        if (!tag.IsEmpty)
        {
            throw new StrictYamlException("tags are not allowed");
        }
    }

    private static JsonValue? ScalarValue(Scalar scalar)
    {
        if (scalar.Value.Length > MaxScalarChars)
        {
            throw new StrictYamlException("a value is longer than 4096 characters");
        }

        // A quoted scalar is always text; a plain one is read the way JSON would: null, a bool, an integer, else text.
        if (scalar.Style != ScalarStyle.Plain)
        {
            return JsonValue.Create(scalar.Value);
        }

        switch (scalar.Value)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return null;
            case "true" or "True" or "TRUE":
                return JsonValue.Create(true);
            case "false" or "False" or "FALSE":
                return JsonValue.Create(false);
        }

        return scalar.Value.Length <= 9
            && scalar.Value.All(char.IsAsciiDigit)
            && int.TryParse(scalar.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? JsonValue.Create(number)
            : JsonValue.Create(scalar.Value);
    }

    private sealed class BuildState(int maxDepth, int maxNodes)
    {
        public int MaxDepth { get; } = maxDepth;

        public int MaxNodes { get; } = maxNodes;

        public int Nodes { get; set; }
    }
}
