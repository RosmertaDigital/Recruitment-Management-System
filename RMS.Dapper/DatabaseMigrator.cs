using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Npgsql;

namespace RMS.Dapper;

/// <summary>
/// Applies DatabaseScripts/*.sql in file name order, once each. An applied script is immutable:
/// editing one is detected by checksum and refused, so every environment runs the same history.
/// </summary>
public sealed class DatabaseMigrator(string connectionString)
{
    private const long LockKey = 7_265_731; // Any constant; stops two deployments migrating at once.

    public async Task<IReadOnlyList<string>> MigrateAsync(CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await db.ExecuteAsync("SELECT pg_advisory_lock(@LockKey)", new { LockKey });
        try
        {
            await db.ExecuteAsync("""
                CREATE TABLE IF NOT EXISTS schema_migration (
                    script_name text PRIMARY KEY,
                    checksum    text NOT NULL,
                    applied_on  timestamptz NOT NULL DEFAULT now())
                """);
            var applied = (await db.QueryAsync<(string Name, string Checksum)>("SELECT script_name, checksum FROM schema_migration"))
                .ToDictionary(x => x.Name, x => x.Checksum);
            var ran = new List<string>();
            foreach (var (name, sql) in Read("Migrations/"))
            {
                var checksum = Checksum(sql);
                if (applied.TryGetValue(name, out var existing))
                {
                    if (existing != checksum)
                        throw new InvalidOperationException($"Migration '{name}' was changed after it was applied. Restore it and add a new script instead.");
                    continue;
                }
                await using var tx = await db.BeginTransactionAsync(ct);
                await db.ExecuteAsync(sql, transaction: tx, commandTimeout: 300);
                await db.ExecuteAsync("INSERT INTO schema_migration(script_name, checksum) VALUES (@name, @checksum)", new { name, checksum }, tx);
                await tx.CommitAsync(ct);
                ran.Add(name);
            }
            return ran;
        }
        finally
        {
            await db.ExecuteAsync("SELECT pg_advisory_unlock(@LockKey)", new { LockKey });
        }
    }

    /// <summary>Fictional records for local evaluation. The host only allows this in Development.</summary>
    public async Task SeedDemoAsync(CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        foreach (var (_, sql) in Read("Demo/"))
        {
            await using var tx = await db.BeginTransactionAsync(ct);
            await db.ExecuteAsync(sql, transaction: tx);
            await tx.CommitAsync(ct);
        }
    }

    private static IEnumerable<(string Name, string Sql)> Read(string prefix)
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!, Encoding.UTF8);
            yield return (resource[prefix.Length..], reader.ReadToEnd());
        }
    }

    // Line endings differ between a Windows checkout and a build server; the content does not.
    private static string Checksum(string sql) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql.ReplaceLineEndings("\n"))));
}
