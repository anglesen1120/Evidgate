using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Contract.Tests;

public sealed class AuthoringGeneratedScriptContractTests
{
    private static JsonNode Load(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractPaths.ContractsDirectory, "schemas", name)))!;

    [Fact]
    public void GeneratedScriptStep_EqualsTheStepBindingSchema()
    {
        var step = Load("generated-script.v1.json")["$defs"]!["step"]!.DeepClone().AsObject();
        var binding = Load("script-step-binding.v1.json")!.AsObject();
        foreach (var metadata in new[] { "$schema", "$id", "title", "description" })
        {
            binding.Remove(metadata);
        }

        JsonNode.DeepEquals(step, binding).ShouldBeTrue(
            $"$defs.step of generated-script.v1.json drifted from script-step-binding.v1.json: {step.ToJsonString()} vs {binding.ToJsonString()}");
    }

    [Fact]
    public void OpenApi_PinsGeneratedScriptRoutesAndSchemas()
    {
        var spec = OpenApiSpec.Load();
        spec.Operation("/projects/{p}/generated-scripts/context", "post")["x-permission"]?.GetValue<string>().ShouldBe("script:generate");
        spec.Operation("/projects/{p}/generated-scripts", "post")["x-permission"]?.GetValue<string>().ShouldBe("script:generate");
        spec.Operation("/projects/{p}/generated-scripts", "get")["x-permission"]?.GetValue<string>().ShouldBe("authoring:read");
        spec.Operation("/projects/{p}/generated-scripts/{s}", "get")["x-permission"]?.GetValue<string>().ShouldBe("authoring:read");
        spec.Operation("/projects/{p}/generated-scripts", "post")["x-permission"]?.GetValue<string>().ShouldBe("script:generate");
        spec.ParameterRefs("/projects/{p}/generated-scripts", "post").ShouldContain("IdempotencyKey");
        spec.ResponseKeys("/projects/{p}/generated-scripts", "post").ShouldBe(["200", "201", "400", "401", "403", "404", "409", "413", "422", "429", "503"]);
        spec.ResponseKeys("/projects/{p}/generated-scripts", "get").ShouldBe(["200", "401", "403", "404", "422", "429", "503"]);
        spec.ResponseKeys("/projects/{p}/generated-scripts/{s}", "get").ShouldBe(["200", "401", "403", "404", "429", "503"]);
        spec.Operation("/projects/{p}/generated-scripts/context", "post")["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!
            .GetValue<string>().ShouldBe("#/components/schemas/ScriptGenerationContextResponse");
    }
}
