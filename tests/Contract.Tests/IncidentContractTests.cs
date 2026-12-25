using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Contract.Tests;

public sealed class IncidentContractTests
{
    [Fact]
    public void IncidentReads_DescribeTypedPagesFiltersAndDetail()
    {
        var spec = OpenApiSpec.Load();
        const string list = "/projects/{p}/incidents";
        const string detail = "/incidents/{i}";
        spec.ParameterRefs(list, "get").ShouldBe(["ProjectId", "Cursor", "Limit", "IncidentStateFilter", "IncidentExecutionKey"], ignoreOrder: true);
        spec.ResponseKeys(list, "get").ShouldContain("422");
        foreach (var (path, schema) in new[] { (list, "IncidentPage"), (detail, "Incident") })
        {
            var operation = spec.Operation(path, "get");
            operation["x-permission"]?.GetValue<string>().ShouldBe("healing:triage");
            operation["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]?.GetValue<string>()
                .ShouldBe("#/components/schemas/" + schema);
        }

        var label = spec.Schema("IncidentLabelSummary");
        label["additionalProperties"]?.GetValue<bool>().ShouldBeFalse();
        label["properties"]!.AsObject().Select(p => p.Key)
            .ShouldBe(["value", "source", "rule_id", "created_at"], ignoreOrder: true);
        label["properties"]?["source"]?["enum"]?.AsArray().Select(v => v!.GetValue<string>())
            .ShouldBe(["rule", "model", "human"]);

        spec.Schema("IncidentPage")["properties"]?["items"]?["items"]?["$ref"]?.GetValue<string>()
            .ShouldBe("#/components/schemas/IncidentListItem");
        foreach (var schema in new[] { "IncidentListItem", "Incident" })
        {
            spec.Schema(schema)["additionalProperties"]?.GetValue<bool>().ShouldBeFalse();
            var members = spec.Schema(schema)["properties"]!.AsObject().Select(p => p.Key).ToArray();
            members.ShouldContain("error_class");
            members.ShouldContain("locator_strategy");
            members.ShouldContain("fingerprint");
            members.ShouldContain("fingerprint_version");
            members.ShouldContain("label");
            foreach (var detailOnly in DetailOnlyMembers)
            {
                members.Contains(detailOnly).ShouldBe(schema == "Incident", $"{schema} {detailOnly}");
            }
        }
    }

    private static readonly string[] DetailOnlyMembers =
    [
        "error_text",
        "error_text_truncated",
        "old_locator",
        "old_locator_name",
        "locator_action",
        "dom_artifact_id",
        "a11y_artifact_id",
        "trace_artifact_id",
        "context_missing",
    ];
}
