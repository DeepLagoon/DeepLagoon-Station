using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.Reconstruction;

// Only the hot writer appends. Ownership passes to the archive worker at ClosedThrough.
// The file is separate from the broken database and never eligible for rotation.
internal static class TraceRecovery
{
    internal static string Name(string source) => source + ".pending";
    private const int Owner = 0x444C5251;

    private static SqliteConnection Open(string file, bool create)
    {
        if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Ссылка вместо очереди восстановления.");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Pooling = false, DefaultTimeout = 2,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA application_id";
            var id = (long) cmd.ExecuteScalar()!;
            if (id != Owner)
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_schema";
                if (!create || id != 0 || (long) cmd.ExecuteScalar()! != 0)
                    throw new InvalidDataException("Неизвестный файл очереди восстановления.");
                cmd.CommandText = $"""
                    BEGIN IMMEDIATE;
                    PRAGMA application_id={Owner};
                    CREATE TABLE pending(token TEXT UNIQUE, data BLOB, prototypes TEXT);
                    COMMIT;
                    """;
                cmd.ExecuteNonQuery();
            }
            cmd.CommandText = "PRAGMA synchronous=FULL";
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal static void Save(string source, TraceArchive.Page page)
    {
        using var db = Open(Name(source), true);
        using var cmd = db.CreateCommand();
        var rows = new ArraySegment<TraceFact>(page.Rows, 0, page.Used);
        cmd.CommandText = "INSERT INTO pending VALUES($id,$data,$prototypes) ON CONFLICT(token) DO NOTHING";
        cmd.Parameters.AddWithValue("$id", page.Token ??= Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$data", TraceCodec.Encode(rows, rows[0].Time));
        cmd.Parameters.AddWithValue("$prototypes", JsonSerializer.Serialize(rows.Select(r => r.Prototype)));
        cmd.ExecuteNonQuery();
        TraceDurability.SyncDirectory(Path.GetDirectoryName(source)!);
    }

    internal static void Restore(string source, CancellationToken stop, Action? afterCommit = null)
    {
        var file = Name(source);
        if (!File.Exists(file)) return;
        // Never reconstruct a missing original from just its tail.
        if (!File.Exists(source)) throw new InvalidDataException("Нет исходной базы для восстановления.");
        using (TraceArchive.Open(source, false)) { } // Reject a truncated or replaced original before migration.
        using (var pending = Open(file, false))
        using (var db = TraceArchive.Open(source, true))
        using (var cmd = pending.CreateCommand())
        {
            using var setup = db.CreateCommand();
            setup.CommandText = """
                PRAGMA synchronous=FULL;
                CREATE TABLE IF NOT EXISTS recovered(token TEXT PRIMARY KEY) WITHOUT ROWID;
                """;
            setup.ExecuteNonQuery();
            cmd.CommandText = "SELECT token,data,prototypes FROM pending ORDER BY rowid";
            using var r = cmd.ExecuteReader();
            var page = new TraceArchive.Page();
            while (r.Read())
            {
                stop.ThrowIfCancellationRequested();
                var prototypes = JsonSerializer.Deserialize<string?[]>(r.GetString(2))!;
                page.Used = 0;
                foreach (var row in TraceCodec.Decode((byte[])r[1]))
                {
                    page.Rows[page.Used] = row with { Prototype = prototypes[page.Used] };
                    page.Used++;
                }
                if (page.Used == 0 || prototypes.Length != page.Used)
                    throw new InvalidDataException("Неверная страница восстановления.");
                page.End = page.Rows[page.Used - 1].Time;
                TraceArchive.Store(db, page, r.GetString(0));
                afterCommit?.Invoke();
            }
        }
        File.Delete(file);
        TraceDurability.SyncDirectory(Path.GetDirectoryName(source)!);
    }
}
