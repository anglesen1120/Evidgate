using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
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
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Npgsql;

namespace Evidgate.Modules.Catalog.Application.Commands;

/// <summary>Register the tests and suites of one commit (<c>POST /v1/projects/{p}/case-registrations</c>).</summary>
/// <param name="ProjectId">The project from the route; it must be the credential's.</param>
/// <param name="Body">The pushed tree.</param>
internal sealed record RegisterCasesCommand(Guid ProjectId, RegisterCasesRequest Body) : ICommand<Result<CaseRegistrationReport>>;

/// <summary>The request caps of the contract, refused before any source is parsed.</summary>
internal sealed class RegisterCasesCommandValidator : AbstractValidator<RegisterCasesCommand>
{
    internal const int MaxFiles = 5000;
    internal const int MaxContentChars = 2 * 1024 * 1024;
    internal const int MaxManifestChars = 1024 * 1024;
    private const int MaxFailures = 20;

    /// <summary>Builds the rules.</summary>
    public RegisterCasesCommandValidator()
    {
        RuleFor(command => command.Body.CommitSha)
            .Must(sha => sha is not null && AsciiShape.IsMatch(sha, 7, 64, AsciiShape.LowerHex, AsciiShape.LowerHex))
            .OverridePropertyName("/commit_sha")
            .WithErrorCode("invalid_format");
        RuleFor(command => command.Body.SuitesManifest)
            .Must(text => text!.Length <= MaxManifestChars)
            .When(command => command.Body.SuitesManifest is not null)
            .OverridePropertyName("/suites_manifest")
            .WithErrorCode("too_large");
        RuleFor(command => command.Body.Files).Custom(CheckFiles);
    }

    private static void CheckFiles(IReadOnlyList<RegisterCasesFile>? files, ValidationContext<RegisterCasesCommand> context)
    {
        if (files is null || files.Count > MaxFiles)
        {
            Fail(context, "/files", files is null ? "required" : "too_many");
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var failures = 0;
        for (var index = 0; index < files.Count && failures < MaxFailures; index++)
        {
            var file = files[index];
            var (field, reason) = file switch
            {
                null => (string.Empty, "required"),
                { Path: var path } when !RepoPath.IsValid(path) => ("/path", "invalid_value"),
                { Content: null } => ("/content", "required"),
                { Content.Length: > MaxContentChars } => ("/content", "too_large"),
                _ when !seen.Add(file.Path!) => ("/path", "duplicate"),
                _ => (string.Empty, null),
            };

            if (reason is not null)
            {
                Fail(context, string.Create(CultureInfo.InvariantCulture, $"/files/{index}{field}"), reason);
                failures++;
            }
        }
    }

    private static void Fail(ValidationContext<RegisterCasesCommand> context, string path, string reason) =>
        context.AddFailure(new ValidationFailure(path, reason) { ErrorCode = reason });
}

/// <summary>
/// Registers cases through <see cref="ICaseIdentityService"/> and the declared suites through
/// <see cref="SuiteRegistrar"/>, all in the request's transaction: a refusal anywhere writes nothing. Only a CI
/// producer token may call it, for its own project; <c>suite:write</c> is needed only when suites are declared.
/// </summary>
[AuditedAction("catalog.case_registration")]
[Permission(Permissions.Case.Write)]
internal sealed class RegisterCasesCommandHandler(
    ICaseIdentityService identity,
    SuiteManifestReader manifests,
    SuiteRegistrar registrar,
    IPermissionEvaluator permissions,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit)
    : ICommandHandler<RegisterCasesCommand, Result<CaseRegistrationReport>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CaseRegistrationReport>> Handle(RegisterCasesCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Catalog, nameof(RegisterCasesCommand));

        // The pipeline does not compare the path with the token's project: this is the only guard.
        if (principals.Current is not { Kind: PrincipalKind.ServicePrincipal, ProjectScope: { } project } principal)
        {
            return Result.Failure<CaseRegistrationReport>(Error.Denied(ApiErrorCode.Forbidden, "only a CI producer token may register cases"));
        }

        if (project != command.ProjectId)
        {
            return Result.Failure<CaseRegistrationReport>(CatalogErrors.ProjectScopeMismatch);
        }

        var suites = await DeclaredSuitesAsync(command.Body.SuitesManifest, principal, cancellationToken).ConfigureAwait(false);
        if (!suites.IsSuccess)
        {
            return Result.Failure<CaseRegistrationReport>(suites.Error!);
        }

        var outcome = await identity
            .RegisterDiscoveredAsync(project, command.Body.CommitSha!, Sources(command.Body), cancellationToken)
            .ConfigureAwait(false);
        if (outcome.Report is not { } report)
        {
            return Result.Failure<CaseRegistrationReport>(Refusal(outcome.Failure!));
        }

        // The identity service accepts an empty tree for an empty project; a push that found no test at all is a
        // wrong root or a wrong checkout there too.
        if (report.Registered + report.Renamed + report.Unchanged + report.Reactivated + report.Conflicts + report.Warnings == 0)
        {
            return Result.Failure<CaseRegistrationReport>(Refusal("empty_tree"));
        }

        var applied = await ApplySuitesAsync(project, suites.Value!, outcome, principal, cancellationToken).ConfigureAwait(false);
        if (!applied.IsSuccess)
        {
            return Result.Failure<CaseRegistrationReport>(applied.Error!);
        }

        var registration = new CaseRegistrationReport(report, applied.Value!);
        Audit(project, registration);
        return Result.Success(registration);
    }

    private static List<SourceFile> Sources(RegisterCasesRequest body) =>
        [.. body.Files!.Select(file =>
        {
            var (framework, language) = SourceKind.Of(file.Path!, file.Content!);
            return new SourceFile(file.Path!, file.Content!, framework, language);
        })];

    // One transaction holds several suite rows, so a save in the app can deadlock with it: retryable, not a fault.
    private async Task<Result<IReadOnlyList<RegisteredSuite>>> ApplySuitesAsync(
        Guid project,
        IReadOnlyList<ManifestSuite> suites,
        CaseSyncOutcome outcome,
        IRequestPrincipal principal,
        CancellationToken cancellationToken)
    {
        try
        {
            return await registrar
                .ApplyAsync(project, suites, outcome.Resolved ?? [], AuditActorResolver.From(principal), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PostgresException contention)
            when (contention.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            return Result.Failure<IReadOnlyList<RegisteredSuite>>(Refusal("sync_busy"));
        }
    }

    // Declaring suites takes the second permission, checked before anything is read or written.
    private async Task<Result<IReadOnlyList<ManifestSuite>>> DeclaredSuitesAsync(
        string? manifest, IRequestPrincipal principal, CancellationToken cancellationToken)
    {
        if (manifest is null)
        {
            return Result.Success<IReadOnlyList<ManifestSuite>>([]);
        }

        var context = tenant.Current ?? throw new TenantContextMissingException();
        var decision = await permissions.EvaluateAsync(Permissions.Suite.Write, principal, context, cancellationToken).ConfigureAwait(false);
        return decision.IsGranted
            ? manifests.Read(manifest)
            : Result.Failure<IReadOnlyList<ManifestSuite>>(decision.ToError());
    }

    // A push that wrote nothing leaves no audit row.
    private void Audit(Guid project, CaseRegistrationReport registration)
    {
        if (RegisterCasesOutcome.Changed(registration))
        {
            audit.Describe(new AuditObject("project", project.ToString("D"), ProjectId: project));
        }
        else
        {
            audit.Suppress();
        }
    }

    private static Error Refusal(string failure) => failure switch
    {
        "project_not_found" => CatalogErrors.ProjectNotFound,
        "sync_busy" => new Error(ApiErrorCode.Unavailable, "another registration of this project is running; retry shortly", 503, Retryable: true),
        "empty_tree" => Error.Unprocessable(ApiErrorCode.EmptyTree, "the pushed tree holds no test case; nothing was changed"),
        "incomplete_tree" => Error.Unprocessable(
            ApiErrorCode.IncompleteTree,
            "the pushed tree lacks more than half of the project's cases; nothing was changed"),
        _ => throw new InvalidOperationException("unknown case registration failure"),
    };
}

/// <summary>What a finished registration amounts to.</summary>
internal static class RegisterCasesOutcome
{
    /// <summary>True when the push wrote any catalog row.</summary>
    /// <param name="report">The report.</param>
    public static bool Changed(CaseRegistrationReport report) =>
        report.Cases.Registered + report.Cases.Renamed + report.Cases.Reactivated + report.Cases.Missing + report.Cases.Revisions > 0
        || report.Suites.Any(suite => suite.Result != RegisteredSuiteResults.Unchanged);
}
