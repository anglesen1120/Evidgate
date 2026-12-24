using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Ingestion.Domain;

namespace Evidgate.Modules.Ingestion.Application;

/// <summary><see cref="ICapabilityReader"/> over this module's validation, binding and negotiation.</summary>
internal sealed class CapabilityReader(Lazy<ContractSchemaSet> schemas, IProtocolNegotiator negotiator) : ICapabilityReader
{
    /// <inheritdoc />
    public Result<CapabilityDocument> Read(JsonElement document, string pathPrefix)
    {
        if (CapabilityBody.Validate(document, schemas.Value, pathPrefix) is { } invalid)
        {
            return Result.Failure<CapabilityDocument>(invalid);
        }

        var bound = CapabilityBinder.Bind(document).Document;
        var negotiation = negotiator.Negotiate(bound, ServerProtocol.Current);

        return negotiation.Accepted
            ? Result.Success(bound)
            : Result.Failure<CapabilityDocument>(CapabilityBody.Rejected(negotiation, pathPrefix));
    }
}
