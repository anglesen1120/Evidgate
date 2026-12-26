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

    [Fact]
    public void OpenApi_PinsContentApproveAndRevisionMembers()
    {
        var spec = OpenApiSpec.Load();
        const string Content = "/projects/{p}/generated-scripts/{s}/content";
        const string Revision = "/projects/{p}/generated-scripts/{s}/revision";
        const string Approve = "/projects/{p}/generated-scripts/{s}/approve";

        spec.Operation(Content, "get")["x-permission"]?.GetValue<string>().ShouldBe("authoring:read");
        spec.ParameterRefs(Content, "get").ShouldContain("GeneratedScriptId");
        spec.ResponseKeys(Content, "get").ShouldBe(["200", "401", "403", "404", "429", "503"]);
        var content200 = spec.Operation(Content, "get")["responses"]!["200"]!;
        content200["headers"]!["ETag"]!["$ref"]!.GetValue<string>().ShouldBe("#/components/headers/ETag");
        content200["headers"]!["Cache-Control"]!["schema"]!["enum"]![0]!.GetValue<string>().ShouldBe("no-store");
        content200["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/GeneratedScriptContentDto");

        spec.Operation(Revision, "get")["x-permission"]?.GetValue<string>().ShouldBe("authoring:read");
        spec.ParameterRefs(Revision, "get").ShouldContain("GeneratedScriptId");
        spec.ResponseKeys(Revision, "get").ShouldBe(["200", "401", "403", "404", "409", "429", "503"]);
        var revision200 = spec.Operation(Revision, "get")["responses"]!["200"]!;
        revision200["headers"]!["Cache-Control"]!["schema"]!["enum"]![0]!.GetValue<string>().ShouldBe("no-store");
        revision200["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/ApprovedScriptRevisionDto");
        Required(spec.Schema("ApprovedScriptRevisionDto")).ShouldBe(["content_hash", "approved_at", "content"]);
        spec.Schema("ApprovedScriptRevisionDto")["properties"]!["content_hash"]!["pattern"]!.GetValue<string>()
            .ShouldBe("^sha256:[0-9a-f]{64}$");

        spec.Operation(Approve, "post")["x-permission"]?.GetValue<string>().ShouldBe("script:generate");
        spec.ParameterRefs(Approve, "post").ShouldContain("GeneratedScriptId");
        spec.ParameterRefs(Approve, "post").ShouldContain("IdempotencyKey");
        spec.ParameterRefs(Approve, "post").ShouldContain("IfMatch");
        spec.ResponseKeys(Approve, "post").ShouldBe(["200", "201", "400", "401", "403", "404", "409", "412", "413", "422", "429", "503"]);
        spec.Operation(Approve, "post")["requestBody"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/ApproveGeneratedScriptRequest");

        spec.ParameterRefs("/projects/{p}/generated-scripts", "get").ShouldContain("GeneratedScriptRevisionStateFilter");
        Required(spec.Schema("GeneratedScriptListItemDto")).ShouldContain("revision_state");
        spec.Schema("GeneratedScriptListItemDto")["properties"]!["revision_state"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/ScriptRevisionState");
        spec.Schema("ScriptRevisionState")["enum"]!.AsArray().Select(v => v!.GetValue<string>())
            .ShouldBe(["none", "approved"]);

        Required(spec.Schema("GeneratedScriptDetailDto")).ShouldContain("revision");
        spec.Schema("GeneratedScriptDetailDto")["properties"]!["revision"]!["$ref"]!.GetValue<string>()
            .ShouldBe("#/components/schemas/ScriptRevisionSummaryDto");
        Required(spec.Schema("ScriptRevisionSummaryDto")).ShouldBe(["state"]);

        spec.Schema("ApproveGeneratedScriptRequest")["additionalProperties"]?.GetValue<bool>().ShouldBeFalse();
        Required(spec.Schema("ApproveGeneratedScriptRequest")).ShouldBe(["content_hash"]);
        Required(spec.Schema("ApproveGeneratedScriptResponse")).ShouldBe(
            ["script_id", "revision_id", "content_hash", "lint_state", "approved_by", "approved_at"]);
    }

    [Fact]
    public void OpenApi_PinsStabilityRoutesAndSchemas()
    {
        var spec = OpenApiSpec.Load();
        const string Check = "/projects/{p}/generated-scripts/{s}/stability-check";
        const string Activate = "/projects/{p}/generated-scripts/{s}/activate";
        const string Retire = "/projects/{p}/generated-scripts/{s}/retire";

        spec.Operation(Check, "post")["x-permission"]?.GetValue<string>().ShouldBe("script:generate");
        spec.ParameterRefs(Check, "post").ShouldContain("GeneratedScriptId");
        spec.ParameterRefs(Check, "post").ShouldContain("IdempotencyKey");
        spec.ResponseKeys(Check, "post").ShouldBe(["200", "400", "401", "403", "404", "409", "413", "422", "429", "503"]);
        spec.Operation(Check, "post")["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!
            .GetValue<string>().ShouldBe("#/components/schemas/ScriptStabilityCheckResponse");

        spec.Operation(Activate, "post")["x-permission"]?.GetValue<string>().ShouldBe("script:generate");
        spec.ParameterRefs(Activate, "post").ShouldContain("GeneratedScriptId");
        spec.ParameterRefs(Activate, "post").ShouldContain("IdempotencyKey");
        spec.ParameterRefs(Activate, "post").ShouldContain("IfMatch");
        spec.ResponseKeys(Activate, "post").ShouldBe(["200", "400", "401", "403", "404", "409", "412", "413", "422", "429", "503"]);
        spec.Operation(Activate, "post")["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!
            .GetValue<string>().ShouldBe("#/components/schemas/ScriptStateResponse");

        spec.Operation(Retire, "post")["x-permission"]?.GetValue<string>().ShouldBe("script:generate");
        spec.ParameterRefs(Retire, "post").ShouldContain("GeneratedScriptId");
        spec.ParameterRefs(Retire, "post").ShouldContain("IdempotencyKey");
        spec.ParameterRefs(Retire, "post").ShouldNotContain("IfMatch");
        spec.ResponseKeys(Retire, "post").ShouldBe(["200", "400", "401", "403", "404", "409", "413", "422", "429", "503"]);
        spec.Operation(Retire, "post")["requestBody"]!["content"]!["application/json"]!["schema"]!["$ref"]!
            .GetValue<string>().ShouldBe("#/components/schemas/RetireGeneratedScriptRequest");
        spec.Operation(Retire, "post")["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!
            .GetValue<string>().ShouldBe("#/components/schemas/ScriptStateResponse");

        spec.Schema("RetireGeneratedScriptRequest")["additionalProperties"]?.GetValue<bool>().ShouldBeFalse();
        Required(spec.Schema("RetireGeneratedScriptRequest")).ShouldBe(["reason"]);
        spec.Schema("ScriptRetireReason")["enum"]!.AsArray().Select(v => v!.GetValue<string>())
            .ShouldBe(["superseded", "obsolete_case", "replaced_by_new_generation", "withdrawn"]);
        Required(spec.Schema("ScriptStateResponse")).ShouldBe(["state", "changed"]);
        Required(spec.Schema("ScriptStabilityCheckResponse")).ShouldBe(["state", "changed", "signal", "runs"]);
        Required(spec.Schema("GeneratedScriptListItemDto")).ShouldContain("stability");
        Required(spec.Schema("GeneratedScriptDetailDto")).ShouldContain("stability");
    }

    private static string[] Required(JsonObject schema) =>
        [.. schema["required"]!.AsArray().Select(entry => entry!.GetValue<string>())];
}
