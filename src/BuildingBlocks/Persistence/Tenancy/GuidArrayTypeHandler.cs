using System.Data;
using Dapper;

namespace Evidgate.BuildingBlocks.Persistence.Tenancy;

/// <summary>
/// Dapper type handler for a PostgreSQL <c>uuid[]</c> column. Npgsql reports the column as
/// <see cref="Array"/>, so without a handler Dapper refuses a positional record whose constructor
/// takes <c>Guid[]</c> (see <see cref="StringArrayTypeHandler"/>).
/// </summary>
/// <remarks>
/// A handler also binds every <c>Guid[]</c> parameter, so <see cref="SetValue"/> passes the array
/// through and Npgsql infers <c>uuid[]</c> as it does without one.
/// </remarks>
internal sealed class GuidArrayTypeHandler : SqlMapper.TypeHandler<Guid[]>
{
    /// <inheritdoc />
    public override Guid[] Parse(object value) => value as Guid[]
        ?? throw new InvalidCastException($"Cannot read {value?.GetType().FullName ?? "null"} as a uuid array.");

    /// <inheritdoc />
    public override void SetValue(IDbDataParameter parameter, Guid[]? value) =>
        parameter.Value = (object?)value ?? DBNull.Value;
}
