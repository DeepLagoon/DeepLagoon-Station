using System.IO;
using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingStore
{
    // Only the filtered snapshot belongs in the permanent slot and recovery archive.
    // Removing a slot's ship also cancels its pending sale in the same transaction.
    private void InitializeRoundReturns()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS parking_round_returns(
                slot TEXT PRIMARY KEY, grid TEXT NOT NULL, checksum TEXT NOT NULL, payout TEXT);
            CREATE TRIGGER IF NOT EXISTS parking_round_return_consumed AFTER UPDATE OF ship ON parking_slots
            WHEN OLD.ship IS NOT NULL AND NEW.ship IS NOT OLD.ship
            BEGIN
                DELETE FROM parking_round_returns WHERE slot=OLD.id;
            END;
            CREATE TRIGGER IF NOT EXISTS parking_round_return_deleted AFTER DELETE ON parking_slots
            BEGIN
                DELETE FROM parking_round_returns WHERE slot=OLD.id;
            END;
            """);
        // A fresh server process always starts a new shift, even after an interrupted save.
        SettleRoundReturns();
    }

    internal void SettleRoundReturns()
    {
        using var transaction = _db.BeginTransaction(deferred: false);
        using var settle = _db.CreateCommand();
        settle.Transaction = transaction;
        settle.CommandText = """
            INSERT INTO parking_payouts(id,owner,character,amount,metadata)
                SELECT json_extract(payout,'$.Id'),json_extract(payout,'$.Owner'),
                       json_extract(payout,'$.Character'),json_extract(payout,'$.Amount'),payout
                FROM parking_round_returns WHERE payout IS NOT NULL;
            DELETE FROM parking_round_returns;
            """;
        settle.ExecuteNonQuery();
        transaction.Commit();
    }

    private static StoredShuttle? ReadRoundReturn(SqliteConnection db, Guid slot, StoredShuttle ship)
    {
        using var read = Command(db, """
            SELECT grid,checksum FROM parking_round_returns
            WHERE slot=$slot AND EXISTS(SELECT 1 FROM parking_slots WHERE id=$slot
                AND phase='stored' AND json_extract(summary,'$.Identity')=$identity
                AND json_extract(summary,'$.Checksum')=$checksum AND json_extract(summary,'$.SavedShift')=$shift)
            """, ("$slot", slot.ToString()), ("$identity", ship.Identity.ToString()),
            ("$checksum", ship.Checksum), ("$shift", ship.SavedShift.ToString()));
        using var reader = read.ExecuteReader();
        if (!reader.Read()) return null;
        var grid = reader.GetString(0);
        var checksum = reader.GetString(1);
        if (Hash(grid) != checksum)
            throw new InvalidDataException("Снимок текущей смены повреждён. Шаттл оставлен в хранилище.");
        return ship with { Grid = grid, Checksum = checksum, FreeReturnAt = TimeSpan.Zero };
    }
}
