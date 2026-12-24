using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Application.Commands;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Domain;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Catalog.Endpoints;

/// <summary>The CI registration route: the delegate reads a capped, closed body; everything else is the pipeline.</summary>
internal static class CaseRegistrationEndpoints
{
    internal const int MaxBodyBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Maps <c>POST /v1/projects/{p}/case-registrations</c>.</summary>
    /// <param name="group">The <c>/v1</c> group.</param>
    public static void MapCaseRegistrationEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/projects/{p}/case-registrations", RegisterAsync)
            .WithBodyLimit(MaxBodyBytes)
            .Accepts<RegisterCasesRequest>("application/json")
            .Produces<CaseRegistrationReport>(StatusCodes.Status200OK)
            .WithSummary("Register the tests and suites a CI job found (03)");
    }

    private static async Task<Result<CaseRegistrationReport>> RegisterAsync(
        Guid p,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var (body, readError) = await CatalogRequestRules
            .ReadAuthenticatedJsonAsync(context, principals, MaxBodyBytes, cancellationToken).ConfigureAwait(false);
        if (readError is not null)
        {
            return Refused(readError);
        }

        RegisterCasesRequest? request;
        try
        {
            request = body.Deserialize<RegisterCasesRequest>(Strict);
        }
        catch (JsonException exception)
        {
            return Refused(Error.Invalid(
                "the body does not match the case registration shape",
                [new ErrorDetail(TextRules.Brief(exception.Path ?? string.Empty, 128), "invalid")]));
        }

        if (request is null)
        {
            return Refused(Error.Invalid("the body must be a JSON object", [new ErrorDetail(string.Empty, "invalid_type")]));
        }

        var result = await mediator.Send(new RegisterCasesCommand(p, request), cancellationToken).ConfigureAwait(false);

        Record(request, result);
        return result;
    }

    private static Result<CaseRegistrationReport> Refused(Error error)
    {
        EvidgateTelemetry.RecordCatalogRegistration("refused");
        return Result.Failure<CaseRegistrationReport>(error);
    }

    // Recorded after the pipeline returned, so a push that was rolled back is never counted as registered.
    private static void Record(RegisterCasesRequest request, Result<CaseRegistrationReport> result)
    {
        if (!result.IsSuccess)
        {
            EvidgateTelemetry.RecordCatalogRegistration(result.Error!.Code == ApiErrorCode.Unavailable ? "busy" : "refused");
            return;
        }

        var report = result.Value!;
        EvidgateTelemetry.RecordCatalogRegistration(
            report.Cases.Conflicts > 0 ? "conflicts" : RegisterCasesOutcome.Changed(report) ? "registered" : "unchanged");

        long bytes = 0;
        foreach (var file in request.Files!)
        {
            bytes += Encoding.UTF8.GetByteCount(file.Content!);
        }

        EvidgateTelemetry.RecordCatalogPushSize(request.Files!.Count, bytes);
    }
}
