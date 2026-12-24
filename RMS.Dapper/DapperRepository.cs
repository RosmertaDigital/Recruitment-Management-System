using System.Data;
using Dapper;
using Npgsql;

namespace RMS.Dapper;

/// <summary>
/// The single entry point for database access. Postgres exceptions are left intact so callers can
/// react to the SQL state, and every call accepts a cancellation token.
/// </summary>
public sealed class DapperRepository(NpgsqlDataSource dataSource)
{
    static DapperRepository()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        SqlMapper.AddTypeHandler(new DateOnlyHandler());
    }

    public async Task<List<T>> QueryAsync<T>(string sql, object? parameters = null, CancellationToken ct = default)
    {
        await using var db = await dataSource.OpenConnectionAsync(ct);
        return (await db.QueryAsync<T>(new CommandDefinition(sql, parameters, cancellationToken: ct))).AsList();
    }

    public async Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? parameters = null, CancellationToken ct = default)
    {
        await using var db = await dataSource.OpenConnectionAsync(ct);
        return await db.QuerySingleOrDefaultAsync<T>(new CommandDefinition(sql, parameters, cancellationToken: ct));
    }

    /// <summary>The values of each row by position, for reports whose columns are described elsewhere.</summary>
    public async Task<List<object?[]>> QueryValuesAsync(string sql, object? parameters = null, CancellationToken ct = default)
    {
        await using var db = await dataSource.OpenConnectionAsync(ct);
        await using var reader = await db.ExecuteReaderAsync(new CommandDefinition(sql, parameters, cancellationToken: ct));
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(ct))
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    public async Task<int> ExecuteAsync(string sql, object? parameters = null, CancellationToken ct = default)
    {
        await using var db = await dataSource.OpenConnectionAsync(ct);
        return await db.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: ct));
    }

    /// <summary>Commits when the work completes. Any exception rolls everything back.</summary>
    public async Task<T> InTransactionAsync<T>(Func<NpgsqlTransaction, Task<T>> work, CancellationToken ct = default)
    {
        await using var db = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var result = await work(tx);
        await tx.CommitAsync(ct);
        return result;
    }

    public Task InTransactionAsync(Func<NpgsqlTransaction, Task> work, CancellationToken ct = default) =>
        InTransactionAsync(async tx => { await work(tx); return true; }, ct);

    private sealed class DateOnlyHandler : SqlMapper.TypeHandler<DateOnly>
    {
        public override void SetValue(IDbDataParameter parameter, DateOnly value) => parameter.Value = value;
        public override DateOnly Parse(object value) => value is DateTime d ? DateOnly.FromDateTime(d) : (DateOnly)value;
    }
}
