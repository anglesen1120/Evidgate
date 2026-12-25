using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>
/// Ask for a hosted run (<c>POST /v1/projects/{p}/hosted-runs</c>). The body travels unparsed so an unauthorized
/// request costs no parse, and the key is claimed inside the transaction that writes the request, run and job.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Body">The raw UTF-8 body, capped by the endpoint.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CreateHostedRunCommand(
    Guid ProjectId,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string IdempotencyKey)
    : ICommand<Result<HostedRunCreated>>, IIdempotentCommand
{
    string IIdempotentCommand.Operation => "hosted_run:create";

    /// <summary>
    /// The RFC 8785 digest of the body, so member order and whitespace replay rather than conflict; a body that
    /// cannot be canonicalized is identified by its raw bytes and then refused by the handler.
    /// </summary>
    public string BodyHash
    {
        get
        {
            try
            {
                return CanonicalHash.Compute(Body.Span);
            }
            catch (Exception exception) when (exception is JsonCanonicalizationException or JsonException)
            {
                return "raw-sha256:" + Convert.ToHexStringLower(SHA256.HashData(Body.Span));
            }
        }
    }
}
