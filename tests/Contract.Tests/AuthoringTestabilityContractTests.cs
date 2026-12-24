using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Contract.Tests;

public sealed class AuthoringTestabilityContractTests
{
    private const string Route = "/projects/{p}/testability";

    [Fact]
    public void OpenApi_PinsTestabilityRouteAndSchemas()
    {
        var spec = OpenApiSpec.Load();
        var operation = spec.Operation(Route, "get");
        operation["x-permission"]?.GetValue<string>().ShouldBe("authoring:read");
        spec.ParameterRefs(Route, "get").ShouldContain("ProjectId");
        spec.ResponseKeys(Route, "get").ShouldBe(["200", "401", "403", "404", "429", "503"]);
        operation["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/ProjectTestabilityDto");

        var text = spec.DocumentedText("getProjectTestability");
        text.ShouldContain("measured when a script is registered");
        text.ShouldContain("never compute one");

        var dto = spec.Schema("ProjectTestabilityDto");
        Required(dto).ShouldBe(["score", "formula_version", "evidence_counts"]);
        dto["properties"]!["score"]!["type"]!.AsArray().Select(v => v!.GetValue<string>())
            .ShouldBe(["integer", "null"]);
        dto["properties"]!["unavailable_reason"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>())
            .ShouldBe(["no_evidence"]);
        dto["properties"]!["evidence_counts"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/TestabilityEvidenceCountsDto");
        dto["properties"]!["measured_at"]!.ShouldNotBeNull();

        Required(spec.Schema("TestabilityEvidenceCountsDto")).ShouldBe(
            ["bound", "not_applicable", "unbound", "cases", "cases_without_element_steps"]);
    }

    private static string[] Required(JsonObject schema) =>
        [.. schema["required"]!.AsArray().Select(entry => entry!.GetValue<string>())];
}
