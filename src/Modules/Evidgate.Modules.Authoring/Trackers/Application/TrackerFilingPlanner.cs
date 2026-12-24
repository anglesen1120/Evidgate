using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The deployment's browser-facing origin, bound from the section the login routes redirect with; a local type so this
/// module never reads another module's options type.
/// </summary>
internal sealed class TrackerIssueLinkOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "EVIDGATE:Login";

    /// <summary>The absolute https origin a browser reaches the platform at, or null.</summary>
    public string? PublicBaseUrl { get; init; }

    // Built from the configured origin alone, never from the request's host.
    internal Uri? Link(string path) =>
        Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var origin)
        && origin.Scheme == Uri.UriSchemeHttps
        && origin.Host.Length > 0
        && origin.UserInfo.Length == 0
            ? new Uri(origin.GetLeftPart(UriPartial.Authority) + path)
            : null;
}

/// <summary>What one filing would send, and where.</summary>
internal sealed record TrackerFilingPlan(TrackerIssueTarget Target, TrackerIssueFacts Facts, TrackerIssueDraft Draft);

/// <summary>
/// The checks and reads every filing step shares. It decides from stored rows only and calls no provider; every refusal
/// therefore happens before anything leaves.
/// </summary>
internal sealed class TrackerFilingPlanner(
    ITrackerConnectionStore connections,
    ITrackerFilingStore filings,
    IFailureFactsReader failures,
    IPermissionEvaluator permissions,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IEnumerable<ITrackerIssueWriter> writers,
    TrackerIssueContent content,
    IOptions<TrackerIssueLinkOptions> links)
{
    internal ITrackerIssueWriter Writer(TrackerProvider provider) => writers.Single(writer => writer.Provider == provider);

    /// <summary>The project's live connection; another project's, tenant's or a disconnected one is not found.</summary>
    internal async ValueTask<Result<TrackerConnectionView>> ConnectionAsync(
        Guid projectId, Guid connectionId, CancellationToken cancellationToken)
    {
        if (AuthoringRules.Project(projectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerConnectionView>(scopeError);
        }

        return await connections.FindAsync(projectId, connectionId, cancellationToken).ConfigureAwait(false) is { } connection
            ? Result.Success(connection)
            : Result.Failure<TrackerConnectionView>(TrackerErrors.ConnectionNotFound);
    }

    /// <summary>Filing needs the read right of the source too: what is filed is what the caller may see.</summary>
    internal async ValueTask<Error?> MayReadAsync(TrackerIssueSource source, CancellationToken cancellationToken)
    {
        if (principals.Current is not { UserId: not null } principal)
        {
            return Error.Forbidden("an issue is filed by a signed-in member");
        }

        var permission = source.IsManual ? Permissions.Authoring.Read : Permissions.Run.Read;
        var decision = await permissions.EvaluateAsync(permission, principal, tenant.Require(), cancellationToken)
            .ConfigureAwait(false);
        return decision.IsGranted ? null : decision.ToError();
    }

    /// <summary>What would be sent now, or why nothing may be.</summary>
    internal async ValueTask<Result<TrackerFilingPlan>> PlanAsync(
        TrackerConnectionView connection, TrackerIssueSource source, CancellationToken cancellationToken)
    {
        if (connection.State != TrackerConnectionState.Active)
        {
            return Result.Failure<TrackerFilingPlan>(TrackerErrors.ReauthRequired);
        }

        if (!connection.CreateIssueEnabled)
        {
            return Result.Failure<TrackerFilingPlan>(TrackerFilingErrors.WriteDisabled);
        }

        var facts = source.IsManual
            ? await ManualAsync(connection.ProjectId, source, cancellationToken).ConfigureAwait(false)
            : await AttemptAsync(connection.ProjectId, source, cancellationToken).ConfigureAwait(false);
        if (!facts.IsSuccess)
        {
            return Result.Failure<TrackerFilingPlan>(facts.Error!);
        }

        var stored = await filings.FindTargetAsync(connection.ProjectId, connection.Id, cancellationToken).ConfigureAwait(false);
        if (Target(connection.Provider, stored) is not { } target)
        {
            return Result.Failure<TrackerFilingPlan>(TrackerFilingErrors.TargetMissing);
        }

        var draft = content.Compose(Writer(connection.Provider), target, facts.Value);
        return draft.IsSuccess
            ? Result.Success(new TrackerFilingPlan(target, facts.Value, draft.Value))
            : Result.Failure<TrackerFilingPlan>(draft.Error!);
    }

    // The web app serves project screens only under their organization.
    private string ProjectPath(Guid projectId) =>
        string.Create(CultureInfo.InvariantCulture, $"/orgs/{tenant.Require().OrgId:D}/projects/{projectId:D}");

    // The stored selection names one Jira project or one Linear team; a free JQL query names none.
    private static TrackerIssueTarget? Target(TrackerProvider provider, TrackerStoredTarget stored)
    {
        if (stored.Selection?.Filter is not { ResourceId.Length: > 0 } filter)
        {
            return null;
        }

        if (provider == TrackerProvider.Linear)
        {
            return new TrackerIssueTarget(filter.ResourceId, null);
        }

        var sameSite = stored.UpstreamResourceId is null
            || string.Equals(stored.UpstreamResourceId, filter.ResourceId, StringComparison.OrdinalIgnoreCase);
        return sameSite && !string.IsNullOrEmpty(filter.ProjectRef)
            ? new TrackerIssueTarget(filter.ResourceId, filter.ProjectRef)
            : null;
    }

    private async ValueTask<Result<TrackerIssueFacts>> ManualAsync(
        Guid projectId, TrackerIssueSource source, CancellationToken cancellationToken)
    {
        var row = await filings.FindManualSourceAsync(projectId, source.ManualResultId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<TrackerIssueFacts>(TrackerFilingErrors.SourceNotFound);
        }

        if (row.Status != "failed")
        {
            return Result.Failure<TrackerIssueFacts>(TrackerFilingErrors.SourceNotFailed);
        }

        if (row.Superseded)
        {
            return Result.Failure<TrackerIssueFacts>(TrackerFilingErrors.SourceSuperseded);
        }

        var url = links.Value.Link(string.Create(
            CultureInfo.InvariantCulture, $"{ProjectPath(projectId)}/authoring/manual-runs/{row.ManualRunId:D}"));
        if (url is null)
        {
            return Result.Failure<TrackerIssueFacts>(TrackerFilingErrors.NoPublicAddress);
        }

        var labels = await failures
            .FindLabelsAsync(projectId, row.EnvironmentRevisionId, row.ReleaseId, cancellationToken)
            .ConfigureAwait(false);
        using var pinned = JsonDocument.Parse(row.Content);
        var title = pinned.RootElement.TryGetProperty("title", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : string.Empty;
        // The pinned content holds the steps document under `steps`, itself {"steps":[…]}.
        var steps = pinned.RootElement.TryGetProperty("steps", out var document)
            ? ScriptCaseSteps.Parse(document.GetRawText())
            : [];
        return Result.Success(new TrackerIssueFacts(
            title,
            [.. steps.Select(step => new TrackerStep(step.Action, step.Expected))],
            row.Note,
            labels.EnvironmentName,
            labels.ReleaseName ?? row.BuildLabel,
            url,
            row.ManualTestCaseId,
            TestCaseId: null));
    }

    private async ValueTask<Result<TrackerIssueFacts>> AttemptAsync(
        Guid projectId, TrackerIssueSource source, CancellationToken cancellationToken)
    {
        var attempt = await failures
            .FindAttemptAsync(projectId, source.RunId, source.ExecutionKey!, source.AttemptNo, cancellationToken)
            .ConfigureAwait(false);
        if (attempt is null)
        {
            return Result.Failure<TrackerIssueFacts>(TrackerFilingErrors.SourceNotFound);
        }

        if (!attempt.Failed)
        {
            return Result.Failure<TrackerIssueFacts>(TrackerFilingErrors.SourceNotFailed);
        }

        var url = links.Value.Link(string.Create(
            CultureInfo.InvariantCulture, $"{ProjectPath(projectId)}/runs/{source.RunId:D}"));
        return url is null
            ? Result.Failure<TrackerIssueFacts>(TrackerFilingErrors.NoPublicAddress)
            : Result.Success(new TrackerIssueFacts(
                attempt.CaseName, [], attempt.FailureMessage, attempt.EnvironmentName, attempt.BuildLabel, url,
                ManualTestCaseId: null, attempt.TestCaseId));
    }
}

/// <summary>The refusals only issue filing answers.</summary>
internal static class TrackerFilingErrors
{
    internal static Error WriteDisabled => Error.Conflict(
        ApiErrorCode.TrackerWriteDisabled, "issue creation is not enabled on this tracker connection");

    internal static Error TargetMissing => Error.Conflict(
        ApiErrorCode.TrackerTargetMissing,
        "select one project (Jira) or team (Linear) to import on this connection; issues are filed there");

    internal static Error NoPublicAddress => Error.Conflict(
        ApiErrorCode.TrackerProviderUnavailable, "this deployment has no public web address to link to");

    internal static Error SourceNotFound => Error.NotFound("there is no such result in this project");

    internal static Error SourceNotFailed => Error.Unprocessable(
        ApiErrorCode.TrackerSourceNotFailed, "only a failed result can be filed");

    internal static Error SourceSuperseded => Error.Unprocessable(
        ApiErrorCode.TrackerSourceSuperseded, "a newer result of this case replaced that one");

    internal static Error PreviewChanged => Error.Conflict(
        ApiErrorCode.TrackerPreviewChanged, "what would be sent changed since the preview; preview again");

    internal static Error OperationNotFound => Error.NotFound("there is no such filing in this project");
}
