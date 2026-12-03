using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed class ParkingControlRequest
{
    public string Action { get; set; } = "";
    public Guid Owner { get; set; }
    public Guid Id { get; set; }
    public Guid Operation { get; set; }
    public string PayloadHash { get; set; } = "";
    public string Expected { get; set; } = "";
    public string Reason { get; set; } = "";
    public string ActorName { get; set; } = "Control";
    public bool Confirmed { get; set; }
    public string ShipZ { get; set; } = "";
    public int Category { get; set; } = -1;
    public Guid Target { get; set; }
}

public sealed partial class ParkingStore
{
    public static string ControlRevision(IReadOnlyDictionary<string, object?> row)
    {
        using var bytes = new MemoryStream();
        foreach (var (key, value) in row.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var name = Encoding.UTF8.GetBytes(key);
            var encoded = value == null ? "n" : value is string text
                ? "s" + Encoding.UTF8.GetByteCount(text) + ":" + text
                : "i" + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            var part = Encoding.UTF8.GetBytes(name.Length + ":" + key + "=" + encoded + ";");
            bytes.Write(part);
        }
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant();
    }

    public Task<bool> ControlMutateAsync(ParkingControlRequest request, StoredShuttle? ship) => Task.Run(() =>
    {
        using var db = FreeParkingConnection();
        using var transaction = db.BeginTransaction(deferred: false);
        int Execute(string sql, params (string, object?)[] parameters)
        {
            using var cmd = db.CreateCommand(); cmd.Transaction = transaction; cmd.CommandText = sql;
            foreach (var (key, value) in parameters) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
            return cmd.ExecuteNonQuery();
        }
        Execute("""CREATE TABLE IF NOT EXISTS control_parking_audit(operation TEXT PRIMARY KEY,payload_hash TEXT NOT NULL,time TEXT NOT NULL,actor TEXT NOT NULL,reason TEXT NOT NULL,action TEXT NOT NULL,slot_id TEXT NOT NULL,owner TEXT NOT NULL,target_owner TEXT NOT NULL,before_json TEXT,after_json TEXT)""");
        using (var prior = db.CreateCommand())
        {
            prior.Transaction = transaction;
            prior.CommandText = "SELECT payload_hash FROM control_parking_audit WHERE operation=$op";
            prior.Parameters.AddWithValue("$op", request.Operation.ToString());
            if (prior.ExecuteScalar() is string previous)
            {
                if (previous != request.PayloadHash) throw new InvalidOperationException("ID операции уже использован для другого изменения");
                return false;
            }
        }
        Dictionary<string, object?> Read(Guid? owner = null)
        {
            using var query = db.CreateCommand(); query.Transaction = transaction;
            query.CommandText = "SELECT * FROM parking_slots WHERE id=$id AND owner=$owner";
            query.Parameters.AddWithValue("$id", request.Id.ToString()); query.Parameters.AddWithValue("$owner", (owner ?? request.Owner).ToString());
            using var reader = query.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Место не найдено у выбранного игрока");
            return Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => reader.IsDBNull(i) ? null : reader.GetValue(i));
        }
        var before = request.Action == "grant" ? null : Read();
        if (before != null && ControlRevision(before) != request.Expected) throw new InvalidOperationException("Место изменилось; обновите список");
        if (before != null && (before["phase"] is not ("empty" or "stored") || (string) before["operation"]! != "" || Convert.ToInt64(before["paid"]) != 0))
            throw new InvalidOperationException("Место участвует в сохранении или выдаче корабля");
        if (request.Action is "category" or "transfer" && (before!["phase"] is not "empty" || before["ship"] != null))
            throw new InvalidOperationException("Менять категорию и владельца можно только у свободного места");
        using (var purchase = db.CreateCommand())
        {
            purchase.Transaction = transaction; purchase.CommandText = "SELECT 1 FROM parking_purchases WHERE owner IN ($owner,$target) AND completed=0";
            purchase.Parameters.AddWithValue("$owner", request.Owner.ToString());
            purchase.Parameters.AddWithValue("$target", request.Target.ToString());
            if (purchase.ExecuteScalar() != null) throw new InvalidOperationException("У игрока незавершённая покупка места");
        }
        var old = before?.GetValueOrDefault("ship") is string saved ? JsonSerializer.Deserialize<StoredShuttle>(saved) : null;
        if (ship != null)
        {
            if (ship.Version != 1 || ship.Identity == Guid.Empty || ship.Grid.Length > 32_000_000 || Hash(ship.Grid) != ship.Checksum ||
                ship.Category < 0 || ship.Category > Convert.ToInt32(before!["category"]) || ship.OriginalPrice <= 0)
                throw new InvalidOperationException("Некорректный снимок или неподходящая категория корабля");
        }
        else if (old == null && request.Action == "clear") throw new InvalidOperationException("Место уже свободно");
        if (request.Action == "grant")
            Execute("INSERT INTO parking_slots(id,owner,category) VALUES($id,$owner,$category)", ("$id", request.Id.ToString()), ("$owner", request.Owner.ToString()), ("$category", request.Category));
        else if (request.Action == "category") Execute("UPDATE parking_slots SET category=$category WHERE id=$id", ("$category", request.Category), ("$id", request.Id.ToString()));
        else if (request.Action == "transfer") Execute("UPDATE parking_slots SET owner=$target WHERE id=$id", ("$target", request.Target.ToString()), ("$id", request.Id.ToString()));
        else if (request.Action == "delete") Execute("DELETE FROM parking_slots WHERE id=$id", ("$id", request.Id.ToString()));
        else Execute("UPDATE parking_slots SET ship=$ship,phase=$phase,operation='',character=-1,paid=0,preserve_upgrades=0,redemption_price=0 WHERE id=$id",
                ("$ship", ship == null ? null : JsonSerializer.Serialize(ship)), ("$phase", ship == null ? "empty" : "stored"), ("$id", request.Id.ToString()));
        if (old != null && request.Action is "import" or "clear" or "delete") RetireCrashIdentity(db, transaction, old.Identity, request.Owner);
        var after = request.Action == "delete" ? null : Read(request.Action == "transfer" ? request.Target : request.Owner);
        var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        Execute("INSERT INTO control_parking_audit VALUES($op,$hash,$time,$actor,$reason,$action,$slot,$owner,$target,$before,$after)",
            ("$op", request.Operation.ToString()), ("$hash", request.PayloadHash), ("$time", DateTime.UtcNow.ToString("O")),
            ("$actor", request.ActorName), ("$reason", request.Reason), ("$action", request.Action), ("$slot", request.Id.ToString()),
            ("$owner", request.Owner.ToString()), ("$target", (request.Action == "transfer" ? request.Target : request.Owner).ToString()),
            ("$before", JsonSerializer.Serialize(before, options)), ("$after", JsonSerializer.Serialize(after, options)));
        transaction.Commit();
        if (old != null && request.Action is "import" or "clear" or "delete") ReleaseStoredVessel(old.Identity);
        if (ship != null) ReserveStoredVessel(ship);
        return true;
    });
}
