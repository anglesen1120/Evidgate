using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// The pool of the <c>evidgate_operator</c> login, the only one that reads tenant data for staff: the grant-bound
/// row policies and the operator directory definer admit no other.
/// </summary>
internal sealed class OperatorDataSource(IOptions<OperatorAuthOptions> options) : IAsyncDisposable
{
    private readonly Lazy<NpgsqlDataSource> _dataSource = new(
        () => new NpgsqlDataSourceBuilder(options.Value.DataConnectionString).Build());

    /// <summary>The pool, or null when the deployment switched staff tenant reads off.</summary>
    internal NpgsqlDataSource? Value =>
        string.IsNullOrWhiteSpace(options.Value.DataConnectionString) ? null : _dataSource.Value;

    public ValueTask DisposeAsync() => _dataSource.IsValueCreated ? _dataSource.Value.DisposeAsync() : ValueTask.CompletedTask;
}
