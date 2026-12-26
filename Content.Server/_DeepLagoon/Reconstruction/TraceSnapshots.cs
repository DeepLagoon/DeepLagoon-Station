using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.Reconstruction;

// A checkpoint is a derived index. Rebuild it from committed block IDs, never from a
// mutable writer world or a timestamp (two consecutive pages may share the same tick).
internal sealed class TraceSnapshots(TraceArchive owner)
{
    private CancellationTokenSource? _stop;
    private Task _worker = Task.CompletedTask;
    private long _next, _encodeMs;
    internal volatile string Fault = "";
    internal long EncodeMs => Interlocked.Read(ref _encodeMs);
    internal bool Busy => !_worker.IsCompleted;
    internal Action? BeforeEncode;

    internal void Committed(string source, long block, long at)
    {
        if (_next == 0) _next = at + 1_800_000;
        if (at < _next || Busy) return;
        _next = at + 1_800_000;
        _stop ??= new();
        var token = _stop.Token;
        _worker = Task.Run(() =>
        {
            try
            {
                Build(source, block, at, token);
                Fault = "";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Fault = $"Снимок пропущен ({ex.GetType().Name}), события сохранены.";
            }
        });
    }

    internal async Task Stop()
    {
        _next = 0;
        if (_stop == null) return;
        _stop.Cancel();
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
        _stop = null;
    }

    private void Build(string source, long target, long at, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var world = new TraceWorld();
        using (var db = TraceArchive.Open(source, false))
        {
            var block = TraceReader.LoadBase(db, world, at, token);
            // Bound each read transaction so a long rebuild cannot indefinitely pin the WAL.
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id,data,path FROM blocks WHERE id>$after AND id<=$target ORDER BY id LIMIT 32";
            cmd.Parameters.AddWithValue("$target", target);
            var cursor = cmd.Parameters.Add("$after", SqliteType.Integer);
            while (block < target)
            {
                YieldToWriter(token);
                cursor.Value = block;
                using var reader = cmd.ExecuteReader();
                if (!reader.HasRows) throw new InvalidDataException("Нет блока для снимка.");
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var fact in TraceReader.Rows(reader))
                        if (fact.State) world.Apply(fact);
                    block = reader.GetInt64(0);
                }
            }
        }

        YieldToWriter(token);
        BeforeEncode?.Invoke();
        var start = Environment.TickCount64;
        var data = TraceCodec.Encode(world.Snapshot(at), at, token);
        Interlocked.Exchange(ref _encodeMs, Environment.TickCount64 - start);
        YieldToWriter(token);
        if (!owner.Reserve()) throw new IOException("Недостаточно места для снимка.");
        using var output = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = source, Pooling = false, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 2,
        }.ToString());
        output.Open();
        using var insert = output.CreateCommand();
        insert.CommandText = "INSERT INTO snapshots VALUES($b,$t,$data)";
        insert.Parameters.AddWithValue("$b", target);
        insert.Parameters.AddWithValue("$t", at);
        insert.Parameters.AddWithValue("$data", data);
        token.ThrowIfCancellationRequested();
        insert.ExecuteNonQuery();
    }

    private void YieldToWriter(CancellationToken token)
    {
        while (owner.Backlog > owner.Capacity / 4 && !token.IsCancellationRequested)
            token.WaitHandle.WaitOne(50);
        token.ThrowIfCancellationRequested();
    }
}
