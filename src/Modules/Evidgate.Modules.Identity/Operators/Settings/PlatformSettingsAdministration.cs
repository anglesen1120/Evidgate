using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Identity.Operators.Settings;

/// <summary>Reading, publishing and listing the registered settings groups for a signed-in operator.</summary>
internal sealed partial class PlatformSettingsAdministration(
    OperatorSessions sessions,
    OperatorSessionStore staff,
    PlatformSettingsStore store,
    IPlatformSettings settings,
    IPlatformSecretProtector protector,
    ILogger<PlatformSettingsAdministration> logger)
{
    internal static readonly Error Unauthenticated = new(
        ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized);

    internal static readonly Error SignInRequired = Error.Denied(
        "sign_in_required", "writing a secret needs a sign-in from the last fifteen minutes; sign in again");

    private static readonly Error UnknownGroup = Error.NotFound("no such settings group");

    /// <summary>The current revision; a group read for the first time gets its baseline revision first.</summary>
    internal async Task<Result<SettingsView>> ViewAsync(
        HttpContext context, string group, CancellationToken cancellationToken)
    {
        if (settings.Find(group) is not { } definition)
        {
            return Result.Failure<SettingsView>(UnknownGroup);
        }

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<SettingsView>(Unauthenticated);
        }

        return await ReadViewAsync(context, definition, hashes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The group's revisions, newest first.</summary>
    internal async Task<Result<SettingsHistoryPage>> HistoryAsync(
        HttpContext context, string group, string? cursor, int limit, CancellationToken cancellationToken)
    {
        if (settings.Find(group) is null)
        {
            return Result.Failure<SettingsHistoryPage>(UnknownGroup);
        }

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<SettingsHistoryPage>(Unauthenticated);
        }

        Guid? beforeId = null;
        if (cursor is not null)
        {
            if (!KeysetCursor.TryDecode(cursor, out _, out var id))
            {
                return Result.Failure<SettingsHistoryPage>(Error.Invalid(
                    "the cursor is not a value this endpoint issued", [new ErrorDetail("cursor", "malformed")]));
            }

            beforeId = id;
        }

        var rows = await store.HistoryAsync(hashes, group, beforeId, limit + 1, cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count <= limit)
        {
            return Result.Success(new SettingsHistoryPage(rows, null));
        }

        rows.RemoveAt(limit);
        return Result.Success(new SettingsHistoryPage(rows, KeysetCursor.Encode(rows[^1].CreatedAt, rows[^1].Id)));
    }

    /// <summary>
    /// Publishes a new revision over <paramref name="expected"/>. Everything that leaves the process happens before
    /// the database takes its lock; a publish that loses leaves only staged secrets, which the sweep erases.
    /// </summary>
    internal async Task<Result<SettingsView>> PublishAsync(
        HttpContext context,
        string group,
        Guid expected,
        SettingsPublishRequest request,
        CancellationToken cancellationToken)
    {
        if (settings.Find(group) is not { } definition)
        {
            return Refused(UnknownGroup);
        }

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Refused(Unauthenticated);
        }

        if (Validate(definition, request) is { } invalid)
        {
            return Refused(invalid);
        }

        var current = await CurrentAsync(definition, hashes, cancellationToken).ConfigureAwait(false);
        if (!current.IsSuccess)
        {
            return Refused(current.Error!);
        }

        if (current.Value.Head.Id != expected)
        {
            return Stale(context, current.Value.Head.Id);
        }

        // Asked before the group's check, which may send the new secret outside; staging asks the database again.
        if ((definition.RequiresRecentSignIn
                || request.Secrets.Values.Any(secret => !string.IsNullOrWhiteSpace(secret)))
            && !await staff.SignedInRecentlyAsync(hashes, cancellationToken).ConfigureAwait(false))
        {
            return Refused(SignInRequired);
        }

        if (await CheckAsync(definition, current.Value, request, cancellationToken).ConfigureAwait(false) is { } rejected)
        {
            return Refused(rejected);
        }

        var secrets = SecretVersions(current.Value);
        foreach (var (slot, secret) in request.Secrets)
        {
            // A blank field keeps the version the slot has.
            if (string.IsNullOrWhiteSpace(secret))
            {
                continue;
            }

            var versionId = Guid.CreateVersion7();
            var ciphertext = protector.Protect(group, slot, versionId, secret);
            var staged = await store.StageAsync(hashes, group, slot, versionId, ciphertext, cancellationToken)
                .ConfigureAwait(false);
            if (staged != "staged")
            {
                return Refused(staged == "sign_in_required" ? SignInRequired : Unauthenticated);
            }

            secrets[slot] = versionId;
        }

        var values = definition.Compose(request.Fields, secrets);
        return await CommitAsync(
                context,
                definition,
                hashes,
                new SettingsPublication(
                    expected, Guid.CreateVersion7(), definition.SchemaVersion, values, CanonicalHash.Compute(values)),
                current.Value,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<Result<SettingsView>> ReadViewAsync(
        HttpContext context,
        PlatformSettingsGroup definition,
        byte[][] hashes,
        CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(definition, hashes, cancellationToken).ConfigureAwait(false);
        if (!current.IsSuccess)
        {
            return Result.Failure<SettingsView>(current.Error!);
        }

        SetETag(context, current.Value.Head.Id);
        return Result.Success(await ViewOfAsync(definition, current.Value, cancellationToken).ConfigureAwait(false));
    }

    private async Task<Result<SettingsView>> CommitAsync(
        HttpContext context,
        PlatformSettingsGroup definition,
        byte[][] hashes,
        SettingsPublication publication,
        StoredSettings previous,
        CancellationToken cancellationToken)
    {
        var answer = await store
            .PublishAsync(hashes, definition.Name, publication, cancellationToken)
            .ConfigureAwait(false);

        switch (answer.Outcome)
        {
            case "published":
                PlatformSettingsMetrics.RecordPublished();
                SetETag(context, publication.Id);
                // Committed already: a caller that has gone away must not turn the answer into a failure.
                return Result.Success(await ViewOfAsync(definition, Committed(publication, previous, answer), CancellationToken.None)
                    .ConfigureAwait(false));
            case "stale":
                return Stale(context, answer.RevisionId!.Value);
            case "sign_in_required":
                return Refused(SignInRequired);
            case "secret_unavailable":
                return Refused(Error.Conflict("secret_unavailable", "the staged secret is gone; send the publish again"));
            case "unauthenticated":
                return Refused(Unauthenticated);
            default:
                throw new InvalidOperationException($"platform_setting_publish answered '{answer.Outcome}'");
        }
    }

    // What this publish committed, built without a second read: that read could fail, or show a later publish.
    private static StoredSettings Committed(
        SettingsPublication publication, StoredSettings previous, SettingsPublishOutcome answer)
    {
        var at = answer.CreatedAt!.Value;
        using var document = JsonDocument.Parse(publication.Values);
        var values = document.RootElement.Clone();
        var before = SecretVersions(previous);
        var rotated = new Dictionary<string, DateTimeOffset>(previous.Rotated, StringComparer.Ordinal);
        foreach (var slot in values.GetProperty("secrets").EnumerateObject())
        {
            if (!before.TryGetValue(slot.Name, out var version) || version != slot.Value.GetGuid())
            {
                rotated[slot.Name] = at;
            }
        }

        var head = new SettingsRevisionHead(
            publication.Id,
            answer.Seq!.Value,
            "platform_operator",
            answer.ActorId,
            SupportRequestIds.RequestId,
            at);
        return new StoredSettings(head, publication.SchemaVersion, values, rotated);
    }

    // A group's first read stores the configured value as its first revision; from then on the revision applies.
    private async Task<Result<StoredSettings>> CurrentAsync(
        PlatformSettingsGroup definition, byte[][] hashes, CancellationToken cancellationToken)
    {
        var stored = await store.ViewAsync(hashes, definition.Name, cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            return Result.Success(stored);
        }

        var baseline = definition.BaselineFields();
        if (definition.Validate(baseline).Count != 0)
        {
            LogBaselineUnusable(logger, definition.Name);
            return Result.Failure<StoredSettings>(new Error(
                ApiErrorCode.Unavailable,
                "the configured values of this group are not usable",
                StatusCodes.Status503ServiceUnavailable));
        }

        var values = definition.Compose(baseline, new Dictionary<string, Guid>());
        await store
            .BootstrapAsync(
                hashes, definition.Name, definition.SchemaVersion, values, CanonicalHash.Compute(values), cancellationToken)
            .ConfigureAwait(false);
        stored = await store.ViewAsync(hashes, definition.Name, cancellationToken).ConfigureAwait(false);

        // No row after the bootstrap means the session ended: both statements answer only a live one.
        return stored is null ? Result.Failure<StoredSettings>(Unauthenticated) : Result.Success(stored);
    }

    private static Error? Validate(PlatformSettingsGroup definition, SettingsPublishRequest request)
    {
        var problems = definition.Validate(request.Fields).ToList();
        foreach (var (name, secret) in request.Secrets)
        {
            var slot = definition.SecretSlots.FirstOrDefault(candidate => candidate.Name == name);
            if (slot is null)
            {
                problems.Add(new ErrorDetail("/secrets", "unknown"));
            }
            else if (secret.Length > slot.MaxLength)
            {
                problems.Add(new ErrorDetail($"/secrets/{slot.Name}", "out_of_range"));
            }
            else if (slot.RefusesBlank && string.IsNullOrWhiteSpace(secret))
            {
                problems.Add(new ErrorDetail($"/secrets/{slot.Name}", "required"));
            }
        }

        return problems.Count == 0 ? null : Error.Invalid("the values are not valid for this group", problems);
    }

    private async Task<Error?> CheckAsync(
        PlatformSettingsGroup definition,
        StoredSettings current,
        SettingsPublishRequest request,
        CancellationToken cancellationToken)
    {
        if (definition.Check is not { } check)
        {
            return null;
        }

        var replaced = request.Secrets
            .Where(secret => !string.IsNullOrWhiteSpace(secret.Value))
            .ToDictionary(secret => secret.Key, secret => secret.Value, StringComparer.Ordinal);
        try
        {
            return await check(
                    new PlatformSettingsCandidate(current.Values.GetProperty("fields"), request.Fields, replaced),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The type only: a provider's message can repeat what it was sent.
            LogCheckFailed(logger, definition.Name, exception.GetType().Name);
            return Error.Unprocessable("settings_check_failed", "the values did not pass the group's check");
        }
    }

    private static Dictionary<string, Guid> SecretVersions(StoredSettings stored) =>
        stored.Values.GetProperty("secrets")
            .EnumerateObject()
            .ToDictionary(slot => slot.Name, slot => slot.Value.GetGuid(), StringComparer.Ordinal);

    private static async Task<SettingsView> ViewOfAsync(
        PlatformSettingsGroup definition, StoredSettings stored, CancellationToken cancellationToken)
    {
        var fields = stored.Values.GetProperty("fields");
        var secrets = new Dictionary<string, SettingsSecretStatus>(StringComparer.Ordinal);
        foreach (var slot in definition.SecretSlots)
        {
            secrets[slot.Name] = stored.Rotated.TryGetValue(slot.Name, out var at)
                ? new SettingsSecretStatus(true, at)
                : new SettingsSecretStatus(
                    slot.Deployed is { } deployed && await deployed(cancellationToken).ConfigureAwait(false), null);
        }

        var applied = definition.Applied(fields, stored.Rotated.Keys.ToArray()).ToDictionary(
            field => field.Key,
            field => new SettingsAppliedValue(
                field.Value.Value,
                field.Value.FromDeployment ? SettingsAppliedValue.Deployment : SettingsAppliedValue.Revision),
            StringComparer.Ordinal);
        return new SettingsView(definition.Name, stored.SchemaVersion, stored.Head, fields, applied, secrets);
    }

    private static Result<SettingsView> Refused(Error error)
    {
        PlatformSettingsMetrics.RecordPublishRefused();
        return Result.Failure<SettingsView>(error);
    }

    private static void SetETag(HttpContext context, Guid revision) =>
        context.Response.Headers.ETag = $"\"{revision:D}\"";

    // The winner's revision id and nothing of what the loser sent.
    private static Result<SettingsView> Stale(HttpContext context, Guid current)
    {
        SetETag(context, current);
        PlatformSettingsMetrics.RecordPublishStale();
        return Result.Failure<SettingsView>(new Error(
            ApiErrorCode.PreconditionFailed,
            $"the group has a newer revision {current:D}; read it again before publishing",
            StatusCodes.Status412PreconditionFailed,
            Details: [new ErrorDetail("If-Match", "stale")]));
    }

    [LoggerMessage(EventId = 2345, Level = LogLevel.Error,
        Message = "the configured values of settings group {Group} are not valid for it")]
    private static partial void LogBaselineUnusable(ILogger logger, string group);

    [LoggerMessage(EventId = 2346, Level = LogLevel.Warning,
        Message = "the check of settings group {Group} failed with {ExceptionType}")]
    private static partial void LogCheckFailed(ILogger logger, string group, string exceptionType);
}
