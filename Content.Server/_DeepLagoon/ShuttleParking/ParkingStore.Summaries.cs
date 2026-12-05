using System.Threading;
using System.Threading.Tasks;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingStore
{
    private readonly CancellationTokenSource _summaryStop = new();
    private Task? _summaryBackfill;
    private int _summaryStopped;
    internal Task SummaryBackfill => _summaryBackfill ?? Task.CompletedTask;
    public Exception? SummaryBackfillError => _summaryBackfill?.Exception?.GetBaseException();

    private void InitializeSlotSummaries()
    {
        // Derived metadata commits in the same transaction as the authoritative
        // snapshot, including writes through recovery, vouchers and admin tools.
        // Never reconstruct the large JSON/YAML blob to display an ordinary list.
        Execute("""
            CREATE TRIGGER IF NOT EXISTS parking_summary_insert AFTER INSERT ON parking_slots
            WHEN NEW.ship IS NOT NULL
            BEGIN
                UPDATE parking_slots SET summary=json_remove(NEW.ship,'$.Grid') WHERE id=NEW.id;
            END;
            CREATE TRIGGER IF NOT EXISTS parking_summary_update AFTER UPDATE OF ship ON parking_slots
            BEGIN
                UPDATE parking_slots SET summary=json_remove(NEW.ship,'$.Grid') WHERE id=NEW.id;
            END;
            CREATE INDEX IF NOT EXISTS parking_summary_pending ON parking_slots(id)
                WHERE ship IS NOT NULL AND summary IS NULL;
            """);
    }

    private void BeginSlotSummaryBackfill(string path)
    {
        if (path == ":memory:") return;
        var token = _summaryStop.Token;
        var origins = _originScan;
        _summaryBackfill = Task.Run(async () =>
        {
            // Avoid parsing two legacy snapshots simultaneously during startup.
            if (origins != null)
            {
                try { await origins.ConfigureAwait(false); }
                catch { /* Origin failures retain their separate reporting/recovery path. */ }
            }
            using var db = FreeParkingConnection();
            while (!token.IsCancellationRequested)
            {
                using var next = db.CreateCommand();
                next.CommandText = "SELECT id FROM parking_slots WHERE ship IS NOT NULL AND summary IS NULL LIMIT 1";
                if (next.ExecuteScalar() is not string id) return;
                using var update = db.CreateCommand();
                update.CommandText = "UPDATE parking_slots SET summary=json_remove(ship,'$.Grid') WHERE id=$id AND summary IS NULL AND ship IS NOT NULL";
                update.Parameters.AddWithValue("$id", id);
                update.ExecuteNonQuery();
                // One row per transaction and a pause between rows: old stores
                // remain readable through the fallback while migration proceeds.
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        });
        _ = _summaryBackfill.ContinueWith(task => { _ = task.Exception; },
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    private void StopSlotSummaryBackfill()
    {
        if (Interlocked.Exchange(ref _summaryStopped, 1) != 0) return;
        _summaryStop.Cancel();
        try { _summaryBackfill?.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch { /* The UI safely falls back to authoritative snapshot metadata. */ }
        _summaryStop.Dispose();
    }
}
