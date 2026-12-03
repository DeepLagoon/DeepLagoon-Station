using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed record ParkingCrashWitness(Guid[] Stored, Guid[] Retired);

public sealed partial class ParkingStore
{
    private void InitializeCrashWitness() => Execute("""
        CREATE TABLE IF NOT EXISTS parking_retired_ships(identity TEXT PRIMARY KEY,owner TEXT NOT NULL);
        """);

    private static void RetireCrashIdentity(SqliteConnection db, SqliteTransaction transaction, Guid identity, Guid owner)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "INSERT INTO parking_retired_ships(identity,owner) VALUES($id,$owner) ON CONFLICT(identity) DO NOTHING";
        command.Parameters.AddWithValue("$id", identity.ToString()); command.Parameters.AddWithValue("$owner", owner.ToString());
        command.ExecuteNonQuery();
    }

    /// <summary>Known model identities only: each lookup uses the parking identity PK/expression index.</summary>
    public Task<ParkingCrashWitness> CrashWitnessAsync(Guid owner, Guid[] identities) => Task.Run(() =>
    {
        var stored = new List<Guid>(); var retired = new List<Guid>();
        using var db = FreeParkingConnection(); using var command = db.CreateCommand();
        command.Parameters.AddWithValue("$owner", owner.ToString()); command.Parameters.Add("$id", SqliteType.Text);
        foreach (var identity in identities)
        {
            if (identity == Guid.Empty) continue;
            command.Parameters["$id"].Value = identity.ToString();
            command.CommandText = "SELECT 1 FROM parking_retired_ships WHERE identity=$id AND owner=$owner";
            if (command.ExecuteScalar() != null) { retired.Add(identity); continue; }
            command.CommandText = "SELECT 1 FROM free_parking WHERE identity=$id AND owner=$owner UNION ALL SELECT 1 FROM free_parking_pending WHERE identity=$id AND json_extract(metadata,'$.Owner')=$owner UNION ALL SELECT 1 FROM parking_slots WHERE json_extract(ship,'$.Identity')=$id AND ship IS NOT NULL AND owner=$owner LIMIT 1";
            if (command.ExecuteScalar() != null) stored.Add(identity);
        }
        return new ParkingCrashWitness(stored.ToArray(), retired.ToArray());
    });
}

public sealed partial class ParkingSystem
{
    public Task<ParkingCrashWitness> CrashWitnessAsync(Guid owner, Guid[] identities) => _store.CrashWitnessAsync(owner, identities);
}
