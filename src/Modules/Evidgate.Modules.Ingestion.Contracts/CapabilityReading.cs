using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Ingestion.Contracts;

/// <summary>
/// The one reader of a capability document for other modules, so they refuse exactly what adapter registration
/// refuses: the <c>capability.v1</c> byte cap, the stored-text guard, the schema, then the protocol negotiation.
/// </summary>
public interface ICapabilityReader
{
    /// <summary>Reads <paramref name="document"/>.</summary>
    /// <param name="document">The capability document as sent.</param>
    /// <param name="pathPrefix">The JSON pointer of the document inside the request body.</param>
    /// <returns>
    /// The bound document, or 422 <c>capability_invalid</c> (schema paths, never values) or 422
    /// <c>unsupported_protocol_major</c>.
    /// </returns>
    Result<CapabilityDocument> Read(JsonElement document, string pathPrefix);
}
