using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>One step of a validated register body, as the command judges and stores it.</summary>
/// <param name="No">The case step number.</param>
/// <param name="BindingState">One of <c>bound</c>, <c>unbound</c>, <c>not_applicable</c>.</param>
/// <param name="Reason">The closed reason of an unbound or not-applicable step.</param>
/// <param name="Source">One of <c>rules</c>, <c>none</c>.</param>
/// <param name="LocatorStrategy">The locator strategy of a bound step.</param>
/// <param name="LocatorValue">The locator value of a bound step.</param>
/// <param name="LocatorName">The accessible name of a role locator, else null.</param>
internal sealed record GeneratedScriptStepInput(
    int No,
    string BindingState,
    string? Reason,
    string Source,
    string? LocatorStrategy,
    string? LocatorValue,
    string? LocatorName);

/// <summary>The parsed and schema-validated body of <c>POST /v1/projects/{p}/generated-scripts</c>.</summary>
/// <param name="CaseId">The manual test case the script was generated from.</param>
/// <param name="CaseVersionNo">The approved case version.</param>
/// <param name="EnvironmentKey">The environment key.</param>
/// <param name="EnvironmentRevisionHash">The environment revision hash the script was generated against.</param>
/// <param name="Content">The whole script text, first line included.</param>
/// <param name="ContentHash">The declared <c>sha256:</c> content hash.</param>
/// <param name="Steps">The step bindings, in the order of the body.</param>
internal sealed record GeneratedScriptRequest(
    Guid CaseId,
    int CaseVersionNo,
    string EnvironmentKey,
    string EnvironmentRevisionHash,
    string Content,
    string ContentHash,
    IReadOnlyList<GeneratedScriptStepInput> Steps);

/// <summary>Validates a register body against <c>generated-script.v1</c> and reads its members from the validated tree.</summary>
internal static class GeneratedScriptRequestParser
{
    /// <summary>The schema key of <c>contracts/schemas/generated-script.v1.json</c>.</summary>
    internal const string SchemaKey = ContractSchemaKeys.GeneratedScript;

    /// <summary>The parsed request, or the 422 the schema's own detail rows produce.</summary>
    /// <param name="body">The request body as the edge parsed it.</param>
    /// <param name="schemas">The compiled contract set of the host.</param>
    internal static (GeneratedScriptRequest? Request, Error? Error) Parse(JsonElement body, ContractSchemaSet schemas)
    {
        ArgumentNullException.ThrowIfNull(schemas);

        var verdict = schemas.Validate(SchemaKey, body);
        if (!verdict.IsValid)
        {
            return (null, AuthoringErrors.InvalidMany(
                "the request body does not match generated-script.v1",
                [.. verdict.Errors.Select(error => new ErrorDetail(error.Path, error.Reason, error.Index))]));
        }

        var steps = new List<GeneratedScriptStepInput>();
        foreach (var step in body.GetProperty("steps").EnumerateArray())
        {
            steps.Add(ReadStep(step));
        }

        return (new GeneratedScriptRequest(
            Guid.Parse(body.GetProperty("manual_test_case_id").GetString()!),
            body.GetProperty("manual_test_case_version_no").GetInt32(),
            body.GetProperty("environment_key").GetString()!,
            body.GetProperty("environment_revision_hash").GetString()!,
            body.GetProperty("content").GetString()!,
            body.GetProperty("content_hash").GetString()!,
            steps), null);
    }

    private static GeneratedScriptStepInput ReadStep(JsonElement step)
    {
        string? strategy = null;
        string? value = null;
        string? name = null;

        if (step.TryGetProperty("locator", out var locator))
        {
            strategy = locator.GetProperty("strategy").GetString();
            value = locator.GetProperty("value").GetString();
            name = locator.TryGetProperty("name", out var locatorName) ? locatorName.GetString() : null;
        }

        return new GeneratedScriptStepInput(
            step.GetProperty("no").GetInt32(),
            step.GetProperty("binding_state").GetString()!,
            step.TryGetProperty("reason", out var reason) ? reason.GetString() : null,
            step.GetProperty("source").GetString()!,
            strategy,
            value,
            name);
    }
}
