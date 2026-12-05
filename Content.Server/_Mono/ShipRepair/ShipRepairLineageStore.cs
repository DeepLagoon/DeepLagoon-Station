using System.IO;
using Microsoft.Data.Sqlite;

namespace Content.Server._Mono.ShipRepair;

/// <summary>Durable invalidation of old equipment generations, including unloaded snapshots.</summary>
public sealed class ShipRepairLineageStore : IDisposable
{
    private readonly SqliteConnection _connection;

    public ShipRepairLineageStore(string path)
    {
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
#if USE_SYSTEM_SQLITE
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
#endif
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _connection.Open();
        using var command = _connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA busy_timeout=1000;
            CREATE TABLE IF NOT EXISTS repair_lineages(identity TEXT PRIMARY KEY, generation INTEGER NOT NULL CHECK(generation >= 0));
            """;
        command.ExecuteNonQuery();
    }

    public Dictionary<Guid, long> Read()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT identity, generation FROM repair_lineages";
        using var reader = command.ExecuteReader();
        var result = new Dictionary<Guid, long>();
        while (reader.Read()) result.Add(Guid.Parse(reader.GetString(0)), reader.GetInt64(1));
        return result;
    }

    public void Advance(IReadOnlyDictionary<Guid, long> expected)
    {
        using var transaction = _connection.BeginTransaction();
        foreach (var (identity, generation) in expected)
        {
            if (identity == Guid.Empty || generation < 0 || generation == long.MaxValue)
                throw new InvalidOperationException("Invalid repair lineage generation.");
            using var read = _connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT generation FROM repair_lineages WHERE identity=$identity";
            read.Parameters.AddWithValue("$identity", identity.ToString("N"));
            var actual = read.ExecuteScalar();
            if ((actual == null ? 0 : Convert.ToInt64(actual)) != generation)
                throw new InvalidOperationException("The repair lineage changed during reconstruction.");
            using var write = _connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = """
                INSERT INTO repair_lineages(identity,generation) VALUES($identity,$next)
                ON CONFLICT(identity) DO UPDATE SET generation=excluded.generation;
                """;
            write.Parameters.AddWithValue("$identity", identity.ToString("N"));
            write.Parameters.AddWithValue("$next", checked(generation + 1));
            write.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void Dispose() => _connection.Dispose();
}
