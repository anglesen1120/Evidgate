using System.Diagnostics;
using Evidgate.BuildingBlocks.Observability.Correlation;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// Which tenant-approved grant, if any, opens one operator request. It reads through the <c>evidgate_operator</c>
/// login, the only one the grant-bound row-level policies admit, and asks the database once per request.
/// </summary>
internal sealed class SupportGrantAccess(IOptions<OperatorAuthOptions> options) : IAsyncDisposable
{
    /// <summary>403: the operator holds no approved grant that covers what was asked.</summary>
    internal static readonly Error NoGrant = Error.Denied(
        "no_support_grant", "no approved support grant covers this request");

    /// <summary>403: every approved grant for this organization has expired or been revoked.</summary>
    internal static readonly Error GrantEnded = Error.Denied(
        "support_grant_expired", "the support grant has expired or was revoked");

    private readonly Lazy<NpgsqlDataSource> _dataSource = new(
        () => new NpgsqlDataSourceBuilder(options.Value.DataConnectionString).Build());

    /// <summary>The grant to run the request under, or why there is none.</summary>
    internal async Task<Result<SupportReadGrant>> ResolveAsync(
        Guid operatorId, Guid orgId, Guid? projectId, string permission, string objectType, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.DataConnectionString))
        {
            return Result.Failure<SupportReadGrant>(NoGrant);
        }

        await using var command = _dataSource.Value.CreateCommand(
            "select grant_id, scopes, project_ids, active from evidgate.operator_grant_lookup(@operator_id, @org_id)");
        command.Parameters.AddWithValue("operator_id", operatorId);
        command.Parameters.AddWithValue("org_id", orgId);

        Guid? approved = null;
        var anyActive = false;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                approved ??= reader.GetGuid(0);
                if (!reader.GetBoolean(3))
                {
                    continue;
                }

                anyActive = true;
                var scopes = await reader.GetFieldValueAsync<string[]>(1, cancellationToken).ConfigureAwait(false);
                var projects = await reader.GetFieldValueAsync<Guid[]>(2, cancellationToken).ConfigureAwait(false);
                if (scopes.Contains(permission, StringComparer.Ordinal)
                    && (projectId is not { } project || projects.Contains(project)))
                {
                    return Result.Success(new SupportReadGrant(
                        operatorId, reader.GetGuid(0), orgId, permission, objectType, SupportRequestIds.RequestId, _dataSource.Value));
                }
            }
        }

        if (approved is not { } grantId)
        {
            return Result.Failure<SupportReadGrant>(NoGrant);
        }

        await RecordRefusedUseAsync(operatorId, grantId, cancellationToken).ConfigureAwait(false);
        return Result.Failure<SupportReadGrant>(anyActive ? NoGrant : GrantEnded);
    }

    public ValueTask DisposeAsync() => _dataSource.IsValueCreated ? _dataSource.Value.DisposeAsync() : ValueTask.CompletedTask;

    private async Task RecordRefusedUseAsync(Guid operatorId, Guid grantId, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.Value.CreateCommand(
            "select evidgate.support_access_refused(@operator_id, @grant_id, @request_id)");
        command.Parameters.AddWithValue("operator_id", operatorId);
        command.Parameters.AddWithValue("grant_id", grantId);
        command.Parameters.Add(new NpgsqlParameter("request_id", NpgsqlDbType.Text)
        {
            Value = (object?)SupportRequestIds.RequestId ?? DBNull.Value,
        });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The request and trace ids the support rows carry, read the way the audit trail reads them.</summary>
internal static class SupportRequestIds
{
    internal static string? RequestId =>
        CorrelationNames.SafeRequestId(Activity.Current?.GetBaggageItem(AuditTrail.RequestIdBaggage));

    internal static string? TraceId => Activity.Current?.TraceId.ToHexString();
}
