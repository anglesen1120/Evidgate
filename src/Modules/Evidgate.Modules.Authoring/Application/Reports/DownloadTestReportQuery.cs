using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>
/// Renders one stored report snapshot as an XLSX, DOCX or PDF file. The renderer reads only the immutable snapshot,
/// so a download carries the same content whenever it is taken; XLSX and DOCX are byte-identical, while PDF
/// carries random trailer ids and is not byte-stable. <paramref name="RequestError"/> carries a format the
/// endpoint refused; it is answered after the refusal gate so an unknown format never reveals whether a report exists.
/// </summary>
internal sealed record DownloadTestReportQuery(Guid ProjectId, Guid ReportId, string Format, Error? RequestError = null)
    : IQuery<Result<IResult>>;

/// <summary>Answers <see cref="DownloadTestReportQuery"/>: the refusal gate, the format error, the PDF render gate for a
/// PDF request, then one snapshot read.</summary>
[Permission(Permissions.Authoring.Read)]
internal sealed class DownloadTestReportQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    TestReportStore store) : IQueryHandler<DownloadTestReportQuery, Result<IResult>>
{
    /// <inheritdoc />
    public async ValueTask<Result<IResult>> Handle(DownloadTestReportQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(DownloadTestReportQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, query.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<IResult>(refusal);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<IResult>(requestError);
        }

        // The PDF gate is taken before the snapshot is read, parsed or mapped, so a busy refusal reveals nothing
        // new about the report and a queued render never holds the payload in memory.
        return query.Format == ReportFormats.Pdf
            ? await ReportPdfRenderGate.RunAsync(() => LoadAndRenderAsync(query, cancellationToken), PdfBusy).ConfigureAwait(false)
            : await LoadAndRenderAsync(query, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<Result<IResult>> LoadAndRenderAsync(DownloadTestReportQuery query, CancellationToken cancellationToken)
    {
        var row = await store.GetAsync(scopes.Require().OrgId, query.ProjectId, query.ReportId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<IResult>(AuthoringErrors.NotFound("the report does not exist in this project"));
        }

        return Render(row.Payload, query.ReportId, query.Format, cancellationToken);
    }

    private static Result<IResult> Render(string payload, Guid reportId, string format, CancellationToken cancellationToken)
    {
        ReportDocument report;
        try
        {
            report = MapPayload(payload);
        }
        catch (JsonException)
        {
            return Result.Failure<IResult>(Unrenderable());
        }
        catch (ReportRenderException error)
        {
            return Result.Failure<IResult>(FromRenderError(error));
        }

        return RenderFile(format, report, reportId, cancellationToken);
    }

    // The JsonDocument is disposed before rendering so the parsed element tree is not retained while PDFsharp lays out.
    private static ReportDocument MapPayload(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        return ReportDocumentMapper.Map(document.RootElement);
    }

    private static Result<IResult> RenderFile(string format, ReportDocument report, Guid reportId, CancellationToken cancellationToken)
    {
        try
        {
            // The response stream is disposed by the framework once the file is written.
            var output = new MemoryStream();
            RenderTo(format, report, output, cancellationToken);
            output.Position = 0;
            return Result.Success<IResult>(Results.Stream(
                output,
                ReportFormats.ContentType(format),
                ReportFormats.FileName(format, reportId)));
        }
        catch (ReportPdfLimitException error)
        {
            return Result.Failure<IResult>(PdfLimit(error));
        }
        catch (ReportRenderException error)
        {
            return Result.Failure<IResult>(FromRenderError(error));
        }
    }

    private static Error FromRenderError(ReportRenderException error) =>
        error.Code == "render_too_large" ? TooLarge() : Unrenderable();

    private static void RenderTo(string format, ReportDocument report, Stream output, CancellationToken cancellationToken)
    {
        switch (format)
        {
            case ReportFormats.Xlsx:
                ReportXlsxRenderer.Render(report, output, cancellationToken);
                break;
            case ReportFormats.Docx:
                ReportDocxRenderer.Render(report, output, cancellationToken);
                break;
            case ReportFormats.Pdf:
                ReportPdfRenderer.Render(report, output, cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "the endpoint validates the format before the query");
        }
    }

    // The message is fixed: the stored snapshot never reaches the response body.
    private static Error Unrenderable() => new(
        ApiErrorCode.ReportUnrenderable,
        "the report snapshot cannot be rendered",
        422);

    // XLSX and DOCX keep their 413; only the PDF limits name the limit and point at the other formats.
    private static Error TooLarge() => new(
        ApiErrorCode.PayloadTooLarge,
        "the report is too large to render in this format",
        413);

    private static Error PdfLimit(ReportPdfLimitException error) => new(
        ApiErrorCode.ReportPdfLimitExceeded,
        error.Message,
        422,
        Retryable: false,
        Details: [new ErrorDetail("/format", error.Reason, Limit: error.Limit, Actual: error.Actual)]);

    private static Error PdfBusy() => new(
        ApiErrorCode.RateLimited,
        "another PDF report is rendering in this process; retry shortly",
        429,
        Retryable: true);
}
