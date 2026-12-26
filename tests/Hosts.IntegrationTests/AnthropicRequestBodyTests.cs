using System.Text.Json;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Hosts.IntegrationTests.AnthropicTestSupport;

namespace Hosts.IntegrationTests;

/// <summary>
/// How a declared response schema is asked for: as the provider's output format with the keywords it refuses removed, or,
/// when it cannot be one, as an instruction in the system prompt.
/// </summary>
public sealed class AnthropicRequestBodyTests
{
    private static readonly AiModelSpec Structured =
        new("m", new AiTokenPrices(1, 1, 0, 0), null, null, 1000, StructuredOutput: true, Effort: null);

    [Fact]
    public void Constraints_The_Provider_Refuses_Are_Removed_And_The_Rest_Is_Sent()
    {
        const string Schema =
            """
            {"type":"object","additionalProperties":false,"required":["items"],
             "properties":{
               "minimum":{"type":"integer","minimum":1,"maximum":9,"exclusiveMinimum":0,"exclusiveMaximum":10,"multipleOf":1},
               "items":{"type":"array","minItems":2,"maxItems":10,"uniqueItems":true,"items":{"$ref":"#/$defs/item"}},
               "one":{"type":"array","minItems":1,"items":{"type":"string","maxLength":5}}},
             "$defs":{"item":{"type":"object","additionalProperties":false,"properties":{"n":{"type":"number","maximum":2}}}}}
            """;

        var body = Body(Structured, Schema);

        body.TryGetProperty("system", out _).ShouldBeFalse();
        var sent = body.GetProperty("output_config").GetProperty("format");
        sent.GetProperty("type").GetString().ShouldBe("json_schema");
        JsonElement.DeepEquals(
            sent.GetProperty("schema"),
            JsonElement.Parse(
                """
                {"type":"object","additionalProperties":false,"required":["items"],
                 "properties":{
                   "minimum":{"type":"integer"},
                   "items":{"type":"array","items":{"$ref":"#/$defs/item"}},
                   "one":{"type":"array","minItems":1,"items":{"type":"string","maxLength":5}}},
                 "$defs":{"item":{"type":"object","additionalProperties":false,"properties":{"n":{"type":"number"}}}}}
                """)).ShouldBeTrue(sent.GetRawText());
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string"}}}""")]
    [InlineData("""{"type":"object","additionalProperties":{"type":"string"}}""")]
    [InlineData("""{"type":"array","items":{"type":"object","properties":{}}}""")]
    [InlineData("""{"oneOf":[{"type":"string"},{"type":"null"}]}""")]
    [InlineData("""{"type":"string","not":{"const":""}}""")]
    [InlineData("""{"type":"string","if":{"const":"a"},"then":{"const":"a"}}""")]
    [InlineData("""{"$ref":"https://schemas.example/other.json"}""")]
    [InlineData("""{"$ref":"#/$defs/missing","$defs":{}}""")]
    [InlineData("""{"$ref":"#/$defs/node","$defs":{"node":{"type":"array","items":{"$ref":"#/$defs/node"}}}}""")]
    [InlineData("""{"type":"array","items":{"$ref":"#"}}""")]
    public void A_Schema_The_Provider_Cannot_Take_Goes_Into_The_System_Prompt(string schema)
    {
        var body = Body(Structured, schema, "Platform rules.");

        body.TryGetProperty("output_config", out _).ShouldBeFalse();
        body.GetProperty("system").GetString().ShouldBe(
            "Platform rules.\n\nReply with one JSON document and nothing else. It must be valid against this JSON Schema:\n"
            + schema);
    }

    [Fact]
    public void A_Model_Without_Structured_Output_Is_Instructed_Instead()
    {
        const string Schema = """{"type":"object","additionalProperties":false}""";

        var body = Body(Structured with { StructuredOutput = false }, Schema);

        body.TryGetProperty("output_config", out _).ShouldBeFalse();
        body.GetProperty("system").GetString().ShouldNotBeNull().ShouldEndWith(Schema);
    }

    [Theory]
    [InlineData("authoring-generation-checklist.v1.json")]
    [InlineData("authoring-generation-test-cases.v1.json")]
    [InlineData("authoring-generation-checklist-translation.v1.json")]
    [InlineData("authoring-generation-test-cases-translation.v1.json")]
    [InlineData("authoring-generation-release-summary.v1.json")]
    [InlineData("authoring-generation-failure-triage.v1.json")]
    public void Every_Generation_Schema_Is_Sent_As_The_Output_Format(string file)
    {
        var schema = File.ReadAllText(Path.Combine(RepositoryPaths.RepoRoot, "contracts", "schemas", file));

        var body = Body(Structured, schema);

        body.GetProperty("output_config").GetProperty("format").GetProperty("schema")
            .GetProperty("required").GetArrayLength().ShouldBeGreaterThan(0);
    }

    private static JsonElement Body(AiModelSpec spec, string schema, string? system = null) =>
        JsonElement.Parse(AnthropicRequestBody.Build(Request(schema: schema, system: system), spec, 100).Span);
}
