using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Endpoints;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// One organization as the platform knows it: never a customer-supplied field. <paramref name="SelfSignedUp"/>
/// is true for a workspace a person made by signing up, false for one staff or an invitation created.
/// </summary>
internal sealed record OrganizationDirectoryEntry(Guid Id, string Status, bool SelfSignedUp);

/// <summary>A page of the directory, in id order.</summary>
internal sealed record OrganizationDirectoryPage(IReadOnlyList<OrganizationDirectoryEntry> Items, string? NextCursor);

/// <summary>
/// The staff directory of organizations. It needs no support grant, so it reads only through a definer that returns
/// the id and the lifecycle status, derives the operator from the live session and records the page before
/// answering: a page whose audit row cannot be written is not returned.
/// </summary>
internal sealed class OrganizationDirectory(OperatorSessions sessions, OperatorDataSource data)
{
    private static readonly Error SwitchedOff = Error.Denied(
        "operator_data_off", "staff reads of organization data are switched off on this deployment");

    /// <summary>The page after <paramref name="cursor"/>, or the first one.</summary>
    internal async Task<Result<OrganizationDirectoryPage>> ListAsync(
        HttpContext context, string? cursor, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<OrganizationDirectoryPage>(SupportGrantRequests.Unauthenticated);
        }

        Guid? after = null;
        if (cursor is not null)
        {
            if (!DirectoryCursor.TryDecode(cursor, out var id))
            {
                return Result.Failure<OrganizationDirectoryPage>(Error.Invalid(
                    "the cursor is not a value this endpoint issued", [new ErrorDetail("cursor", "malformed")]));
            }

            after = id;
        }

        if (data.Value is not { } dataSource)
        {
            return Result.Failure<OrganizationDirectoryPage>(SwitchedOff);
        }

        return await ReadAsync(dataSource, hashes, after, limit, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<OrganizationDirectoryPage>> ReadAsync(
        NpgsqlDataSource dataSource, byte[][] hashes, Guid? after, int limit, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "select outcome, organization_id, lifecycle_status, self_signed_up "
            + "from evidgate.operator_organization_directory(@hashes, @after, @limit, @request_id)");
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = hashes });
        command.Parameters.Add(new NpgsqlParameter<Guid?>("after", after));
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.Add(new NpgsqlParameter<string?>("request_id", SupportRequestIds.RequestId));

        // The statement is one implicit transaction: its audit row is committed only when the reader completes, so
        // every row is read, and the reader closed without error, before the page is handed out.
        var entries = new List<OrganizationDirectoryEntry>(limit + 1);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.GetString(0) != "listed")
                {
                    return Result.Failure<OrganizationDirectoryPage>(SupportGrantRequests.Unauthenticated);
                }

                entries.Add(new OrganizationDirectoryEntry(reader.GetGuid(1), reader.GetString(2), reader.GetBoolean(3)));
            }
        }

        if (entries.Count <= limit)
        {
            return Result.Success(new OrganizationDirectoryPage(entries, null));
        }

        entries.RemoveAt(limit);
        return Result.Success(new OrganizationDirectoryPage(entries, DirectoryCursor.Encode(entries[^1].Id)));
    }
}

/// <summary>
/// The directory's cursor: the last id of the page and a short digest of it, so a value edited by hand is refused
/// instead of silently starting somewhere else. It carries no authority.
/// </summary>
internal static class DirectoryCursor
{
    private const int IdLength = 36;

    private const int DigestBytes = 4;

    internal static string Encode(Guid id)
    {
        var text = id.ToString("D");
        var digest = SHA256.HashData(Encoding.ASCII.GetBytes("organization-directory:" + text));
        return $"{text}.{Convert.ToHexStringLower(digest.AsSpan(0, DigestBytes))}";
    }

    /// <summary>False for anything <see cref="Encode"/> did not produce.</summary>
    internal static bool TryDecode(string cursor, out Guid id)
    {
        id = default;
        return cursor.Length == IdLength + 1 + (DigestBytes * 2)
            && Guid.TryParseExact(cursor.AsSpan(0, IdLength), "D", out id)
            && string.Equals(Encode(id), cursor, StringComparison.Ordinal);
    }
}
