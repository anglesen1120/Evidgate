using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Domain;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>The parsed body of a hosted run request.</summary>
internal sealed record HostedRunBody(
    Guid ManifestId,
    JsonElement Components,
    Guid? ReleaseId,
    Guid ScriptRevisionId,
    string ContentHash,
    Guid OriginId)
{
    /// <summary>
    /// The body against its closed schema (<c>hosted-run-request.v1</c>), with the storable-text and component rules
    /// an ordinary run create applies. Every member read after the schema passed has the shape it declares.
    /// </summary>
    internal static Result<HostedRunBody> Parse(ReadOnlyMemory<byte> bytes, ContractSchemaSet schemas)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return Invalid("the request body is not JSON", ApiErrorCode.RequestInvalid);
        }

        using var parsed = document;
        var body = parsed.RootElement;

        // Before any member name is read: a lone-surrogate name throws, and jsonb can carry neither it nor a NUL.
        if (body.ValueKind != JsonValueKind.Object || UnstorableJsonText.HasUnstorableText(body))
        {
            return Invalid("the request body must be a JSON object of storable text", ApiErrorCode.RequestInvalid);
        }

        var verdict = schemas.Validate(ContractSchemaKeys.HostedRunRequest, body);
        if (!verdict.IsValid)
        {
            return Result.Failure<HostedRunBody>(Error.Invalid(
                "the request body does not match the hosted run request", JobSpecRules.SchemaDetails(verdict)));
        }

        var (components, componentsRefusal) = CreateRunCommandHandler.ParseComponents(body);
        if (componentsRefusal is not null)
        {
            return Result.Failure<HostedRunBody>(componentsRefusal);
        }

        var (releaseId, releaseRefusal) = RunReleaseBinding.ParseReleaseId(body);
        if (releaseRefusal is not null)
        {
            return Result.Failure<HostedRunBody>(releaseRefusal);
        }

        return Result.Success(new HostedRunBody(
            body.GetProperty("manifest_id").GetGuid(),
            components!.Value.Clone(),
            releaseId,
            body.GetProperty("script_revision_id").GetGuid(),
            body.GetProperty("content_hash").GetString()!,
            body.GetProperty("origin_id").GetGuid()));
    }

    private static Result<HostedRunBody> Invalid(string message, string reason) =>
        Result.Failure<HostedRunBody>(Error.Invalid(message, [new ErrorDetail(string.Empty, reason)]));
}
