using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;
using FluentValidation;
using Mediator;

namespace Evidgate.Modules.Catalog.Application.Commands;

/// <summary>Register an identity and bind it before any report names it (<c>POST /v1/projects/{p}/case-import-mappings</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Body">The identity and its case.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CreateCaseImportMappingCommand(Guid ProjectId, CreateCaseImportMappingRequest Body, string IdempotencyKey)
    : ICommand<Result<CaseImportMappingDto>>, IIdempotentCommand;

/// <summary>Shape validation of <see cref="CreateCaseImportMappingCommand"/>: what report ingest could have observed.</summary>
internal sealed class CreateCaseImportMappingCommandValidator : AbstractValidator<CreateCaseImportMappingCommand>
{
    /// <summary>Builds the rules.</summary>
    public CreateCaseImportMappingCommandValidator()
    {
        RuleFor(command => command.Body.ProducerId).Matches(@"\A[a-z][a-z0-9-]{0,63}\z").WithErrorCode("invalid_format");
        RuleFor(command => command.Body)
            .Must(body => CaseImportLimits.IsStorable(body.SuiteKey, body.Name))
            .OverridePropertyName("name")
            .WithErrorCode("invalid_value");
        RuleFor(command => command.Body.CaseId).NotEmpty().WithErrorCode("required");
    }
}

/// <summary>Bind a pending identity to a case, or dismiss it (<c>POST /v1/case-import-mappings/{m}/resolve</c>).</summary>
/// <param name="MappingId">The mapping from the route.</param>
/// <param name="Body">Exactly one of the case to bind and <c>dismiss</c>.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record ResolveCaseImportMappingCommand(Guid MappingId, ResolveCaseImportMappingRequest Body, string IdempotencyKey)
    : ICommand<Result<CaseImportMappingDto>>, IIdempotentCommand;

/// <summary>Shape validation of <see cref="ResolveCaseImportMappingCommand"/>.</summary>
internal sealed class ResolveCaseImportMappingCommandValidator : AbstractValidator<ResolveCaseImportMappingCommand>
{
    /// <summary>The only action word.</summary>
    internal const string Dismiss = "dismiss";

    /// <summary>Builds the rules.</summary>
    public ResolveCaseImportMappingCommandValidator()
    {
        RuleFor(command => command.Body.Action)
            .Equal(Dismiss)
            .WithErrorCode("invalid_value")
            .When(command => command.Body.Action is not null);
        RuleFor(command => command.Body)
            .Must(body => body.CaseId.HasValue != (body.Action is not null))
            .OverridePropertyName("case_id")
            .WithErrorCode("exactly_one_of_case_id_and_action");
        RuleFor(command => command.Body.CaseId)
            .Must(caseId => caseId != Guid.Empty)
            .OverridePropertyName("case_id")
            .WithErrorCode("invalid_value");
    }
}

/// <summary>Handler of <see cref="CreateCaseImportMappingCommand"/>: 201 for a new identity, 200 for one already known.</summary>
[AuditedAction("case_import.create")]
[Permission(Permissions.Case.Write)]
internal sealed class CreateCaseImportMappingCommandHandler(
    ITenantDb db,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit)
    : ICommandHandler<CreateCaseImportMappingCommand, Result<CaseImportMappingDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CaseImportMappingDto>> Handle(CreateCaseImportMappingCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Catalog, nameof(CreateCaseImportMappingCommand));

        if (CatalogScope.Project(command.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<CaseImportMappingDto>(mismatch);
        }

        var exists = await db.ScalarAsync<int?>(CatalogReadSql.ProjectExists, new { project_id = command.ProjectId }, cancellationToken).ConfigureAwait(false);
        if (exists is null)
        {
            return Result.Failure<CaseImportMappingDto>(CatalogErrors.ProjectNotFound);
        }

        var body = command.Body;
        var (suite, hash) = CaseImportKey.Of(body.ProducerId, body.SuiteKey, body.Name);
        var key = new { project_id = command.ProjectId, producer_id = body.ProducerId, suite_key = suite, name_hash = hash };
        var inserted = await db.ExecuteAsync(
            CaseImportSql.InsertIfMissing,
            new { id = Guid.CreateVersion7(), key.project_id, key.producer_id, key.suite_key, key.name_hash, display_name = body.Name },
            cancellationToken).ConfigureAwait(false) > 0;
        var row = await db.QuerySingleOrDefaultAsync<CaseImportRow>(CaseImportSql.LockByKey, key, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the imported identity is not readable after its insert");

        var bound = await CaseImportDecision.BindAsync(db, row, body.CaseId, principals.Current?.UserId, cancellationToken).ConfigureAwait(false);
        if (bound.Error is { } refused)
        {
            return Result.Failure<CaseImportMappingDto>(refused);
        }

        CaseImportDecision.Record(audit, row.Id, bound.Changed || inserted);
        return Result.Success(bound.Row!.ToDto(), inserted ? 201 : 200);
    }
}

/// <summary>
/// Handler of <see cref="ResolveCaseImportMappingCommand"/>: the row is locked, so of two decisions one wins and the other
/// reads it. Repeating a decision answers 200; another one is 409 <c>mapping_conflict</c>.
/// </summary>
[AuditedAction("case_import.resolve")]
[Permission(Permissions.Case.Write)]
internal sealed class ResolveCaseImportMappingCommandHandler(
    ITenantDb db,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit)
    : ICommandHandler<ResolveCaseImportMappingCommand, Result<CaseImportMappingDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CaseImportMappingDto>> Handle(ResolveCaseImportMappingCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Catalog, nameof(ResolveCaseImportMappingCommand));

        var row = await db.QuerySingleOrDefaultAsync<CaseImportRow>(CaseImportSql.LockById, new { id = command.MappingId }, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<CaseImportMappingDto>(CaseImportDecision.NotFound);
        }

        if (CatalogScope.Project(row.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<CaseImportMappingDto>(mismatch);
        }

        var resolvedBy = principals.Current?.UserId;
        var decided = command.Body.CaseId is { } caseId
            ? await CaseImportDecision.BindAsync(db, row, caseId, resolvedBy, cancellationToken).ConfigureAwait(false)
            : await CaseImportDecision.DismissAsync(db, row, resolvedBy, cancellationToken).ConfigureAwait(false);
        if (decided.Error is { } refused)
        {
            return Result.Failure<CaseImportMappingDto>(refused);
        }

        CaseImportDecision.Record(audit, row.Id, decided.Changed);
        return Result.Success(decided.Row!.ToDto());
    }
}
