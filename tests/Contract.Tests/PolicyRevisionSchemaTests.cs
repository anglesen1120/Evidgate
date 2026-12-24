using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Shouldly;
using Xunit;

namespace Contract.Tests;

/// <summary>The policy body's release-evidence members, as the published schema accepts and refuses them.</summary>
public sealed class PolicyRevisionSchemaTests
{
    private const string Id = "0190a000-0000-7000-8000-000000000001";

    private static readonly Lazy<ContractSchemaSet> Schemas = new(() => ContractSchemaSet.Load(ContractPaths.ContractsDirectory));

    [Theory]
    [InlineData("""{"release_evidence":"automated"}""")]
    [InlineData("""{"release_evidence":"manual"}""")]
    [InlineData("""{"release_evidence":"both","manual_required":{}}""")]
    [InlineData($$$"""{"release_evidence":"manual","manual_required":{"feature_node_ids":["{{{Id}}}"],"requirement_ids":["{{{Id}}}"],"min_priority":"critical"}}""")]
    public void ManualFields_Accepted(string body) => IsValid(body).ShouldBeTrue();

    [Theory]
    [InlineData("""{"release_evidence":"MANUAL"}""")]
    [InlineData("""{"release_evidence":null}""")]
    [InlineData("""{"manual_required":{"feature_node_ids":["not-a-uuid"]}}""")]
    [InlineData($$$"""{"manual_required":{"requirement_ids":["{{{Id}}}","{{{Id}}}"]}}""")]
    [InlineData("""{"manual_required":{"min_priority":"urgent"}}""")]
    [InlineData("""{"manual_required":{"case_ids":[]}}""")]
    public void ManualFields_Refused(string body) => IsValid(body).ShouldBeFalse();

    private static bool IsValid(string body)
    {
        using var document = JsonDocument.Parse(body);
        return Schemas.Value.Validate(ContractSchemaKeys.PolicyRevision, document.RootElement).IsValid;
    }
}
