using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Domain;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;
using FluentValidation;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Catalog.Application.Commands;

/// <summary>Create a suite (<c>POST /v1/projects/{p}/suites</c>, 03.2.1 §5).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Name">Display name.</param>
/// <param name="Slug">Slug, unique in the project.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
/// <param name="Platform">Taxonomy of the suite (03.1.4); null means <c>web</c>.</param>
/// <param name="Level">Its level; null means the platform's default level.</param>
/// <param name="Purpose">Its purpose; null means <c>regression</c>.</param>
internal sealed record CreateSuiteCommand(
    Guid ProjectId,
    string Name,
    string Slug,
    string IdempotencyKey,
    string? Platform = null,
    string? Level = null,
    string? Purpose = null)
    : ICommand<Result<SuiteDto>>, IIdempotentCommand;

/// <summary>Shape validation of <see cref="CreateSuiteCommand"/>.</summary>
internal sealed class CreateSuiteCommandValidator : AbstractValidator<CreateSuiteCommand>
{
    /// <summary>Builds the rules.</summary>
    public CreateSuiteCommandValidator()
    {
        RuleFor(command => command.Name)
            .Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 128 && TextRules.IsClean(name))
            .WithErrorCode("invalid_length");
        RuleFor(command => command.Slug)
            .Must(slug => slug is not null && AsciiShape.IsMatch(slug, 2, 63, AsciiShape.LowerAlnum, AsciiShape.LowerAlnumDash, AsciiShape.LowerAlnum))
            .WithErrorCode("invalid_format");
        RuleFor(command => command.Platform)
            .Must(platform => Taxonomy.Canonical(platform, Taxonomy.Platforms) is not null)
            .WithErrorCode("invalid_value")
            .When(command => command.Platform is not null);
        RuleFor(command => command.Level)
            .Must(level => Taxonomy.Canonical(level, Taxonomy.Levels) is not null)
            .WithErrorCode("invalid_value")
            .When(command => command.Level is not null);
        RuleFor(command => command.Purpose)
            .Must(purpose => Taxonomy.Canonical(purpose, Taxonomy.Purposes) is not null)
            .WithErrorCode("invalid_value")
            .When(command => command.Purpose is not null);
    }
}

/// <summary>Handler of <see cref="CreateSuiteCommand"/>: 404 for a project the tenant cannot see, 409 <c>suite_slug_taken</c>.</summary>
[AuditedAction("suite.create")]
[Permission(Permissions.Suite.Write)]
internal sealed class CreateSuiteCommandHandler(SuiteWriter writer, IAuditTrail audit)
    : ICommandHandler<CreateSuiteCommand, Result<SuiteDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<SuiteDto>> Handle(CreateSuiteCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Catalog, nameof(CreateSuiteCommand));

        var created = await writer.CreateAsync(
            command.ProjectId, command.Name, command.Slug, command.Platform, command.Level, command.Purpose, cancellationToken).ConfigureAwait(false);
        if (!created.IsSuccess)
        {
            return created;
        }

        audit.Describe(new AuditObject("suite", created.Value!.Id.ToString("D")));
        return created;
    }
}

/// <summary>Create a suite revision (<c>POST /v1/suites/{s}/revisions</c>, 03.2.1 AC1–AC5).</summary>
/// <param name="SuiteId">The suite from the route.</param>
/// <param name="Body">The authored revision.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CreateSuiteRevisionCommand(Guid SuiteId, CreateSuiteRevisionRequest Body, string IdempotencyKey)
    : ICommand<Result<SuiteRevisionHead>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CreateSuiteRevisionCommand"/>. The suite row is locked first, which serialises the allocation of
/// <c>revision_no</c> (AC5): two concurrent creates get n and n+1, never a lost revision. Identical content (same hash in
/// the same suite) returns the existing revision and allocates nothing. Everything is written in one transaction with
/// a handful of set-based statements, whatever the size of the revision.
/// </summary>
[AuditedAction("suite_revision.create")]
[Permission(Permissions.Suite.Write)]
internal sealed class CreateSuiteRevisionCommandHandler(SuiteWriter writer, IAuditTrail audit)
    : ICommandHandler<CreateSuiteRevisionCommand, Result<SuiteRevisionHead>>
{
    /// <inheritdoc />
    public async ValueTask<Result<SuiteRevisionHead>> Handle(CreateSuiteRevisionCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Catalog, nameof(CreateSuiteRevisionCommand));

        var head = await writer.CreateRevisionAsync(command.SuiteId, command.Body, cancellationToken).ConfigureAwait(false);
        if (!head.IsSuccess)
        {
            return head;
        }

        audit.Describe(new AuditObject("suite_revision", head.Value!.SuiteRevisionId!.Value.ToString("D")));
        return head;
    }
}
