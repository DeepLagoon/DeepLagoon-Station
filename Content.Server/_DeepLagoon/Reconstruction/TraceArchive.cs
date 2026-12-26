using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Content.Shared._DeepLagoon.Reconstruction;
using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.Reconstruction;

/// <summary>Single producer on the tick thread, bounded storage. No writer task ever reads a live entity.</summary>
public sealed class TraceArchive : IAsyncDisposable
{
    internal sealed class Page(bool closing = false)
    {
        public readonly TraceFact[] Rows = closing ? [] : new TraceFact[1024];
        public int Used, Round, Chars;
        public long End, Checkpoint, QueuedAt, CommitMs;
        public string? Token;
        public bool Publish;
        public readonly bool Closing = closing;
    }

    private readonly ConcurrentQueue<Page> _pool = new();
    // Data pages are bounded by the fixed pool. Closing markers must still get through a full queue.
    private readonly Channel<Page> _queue = Channel.CreateUnbounded<Page>(new UnboundedChannelOptions
        { SingleWriter = true, SingleReader = true });
    private readonly Task _writer, _cold;
    private readonly object _pauseGate = new();
    private readonly CancellationTokenSource _coldStop = new();
    private long _roundStart, _accepted, _deferred, _waitMs, _commitMs;
    private int _closed;
    internal TraceSnapshots Snapshots { get; }
    internal long Unconfirmed => Math.Max(0, Interlocked.Read(ref _accepted) - Written - Deferred);
    internal long Deferred => Interlocked.Read(ref _deferred);
    internal long WaitMs => Interlocked.Read(ref _waitMs);
    internal long CommitMs => Interlocked.Read(ref _commitMs);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _root;
    private readonly long _limit;
    private readonly Func<bool>? _reserveCheck;
    private Page? _page;
    private long _lost, _committed, _committedAt, _pauseAt, _last, _bytes, _pauses;
    private long _issuedCheckpoint, _savedCheckpoint;
    private long _rejected, _pausedMs, _writeMs, _maxWriteMs, _rate, _rateAt, _rateCount;
    private volatile string _fault = "";
    private int _paused, _peak, _completed, _queued;
    internal TraceStorage? Storage { get; }
    public int Capacity { get; }
    internal bool CheckpointSaved => _issuedCheckpoint > 0 && Interlocked.Read(ref _savedCheckpoint) == _issuedCheckpoint;
    public long Lost => Interlocked.Read(ref _lost);
    public long Rejected => Interlocked.Read(ref _rejected);
    public long Pauses => Interlocked.Read(ref _pauses);
    public long PauseAt => Interlocked.Read(ref _pauseAt);
    public long PausedMs => Interlocked.Read(ref _pausedMs);
    public long WriteMs => Interlocked.Read(ref _writeMs);
    public long MaxWriteMs => Interlocked.Read(ref _maxWriteMs);
    public long Rate => Interlocked.Read(ref _rate);
    public int Peak => _peak;
    public long LastCommitted => Interlocked.Read(ref _committedAt);
    public long Written => Interlocked.Read(ref _committed);
    public long Bytes => Interlocked.Read(ref _bytes);
    public bool Paused => Volatile.Read(ref _paused) != 0;
    public string Fault => _fault;
    public int Backlog => Volatile.Read(ref _queued);
    public string Root => _root;
    public Task Completion => _writer;

    public TraceArchive(string root, long limit = 50_000_000_000L, int capacity = 256,
        Func<bool>? reserveCheck = null, string? archiveDirectory = null, long archiveLimit = 100_000_000_000L)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _root = Path.GetFullPath(root);
        _limit = limit;
        _reserveCheck = reserveCheck;
        Capacity = capacity;
        if (!string.IsNullOrWhiteSpace(archiveDirectory))
            Storage = new TraceStorage(_root, archiveDirectory, archiveLimit,
                reserveCheck == null ? null : _ => reserveCheck());
        for (var i = 0; i <= capacity; i++) _pool.Enqueue(new());
        Snapshots = new(this);
        _cold = Storage == null ? Task.CompletedTask : Task.Run(() => Storage.Run(_coldStop.Token));
        _writer = Task.Run(Run);
    }

    public bool TryWrite(int round, in TraceFact row)
    {
        if (round <= _closed || _completed != 0) return false;
        if (Paused) { Interlocked.Increment(ref _rejected); return false; }
        if (_page != null && _page.Round != round) Flush();
        if (_page == null)
        {
            if (Backlog >= Capacity || !_pool.TryDequeue(out _page))
            {
                Interlocked.Increment(ref _rejected);
                Pause(row.Time);
                return false;
            }
            _page.Round = round;
        }
        _page.Rows[_page.Used++] = row;
        _page.End = _last = row.Time;
        if (row.Kind == TraceKind.Checkpoint) _page.Checkpoint = ++_issuedCheckpoint;
        _page.Chars += row.Detail?.Length ?? 0;
        if (_page.Used == _page.Rows.Length || _page.Chars >= 131072) Flush();
        return true;
    }

    private void Pause(long at)
    {
        Interlocked.CompareExchange(ref _pauseAt, at, 0);
        if (Interlocked.Exchange(ref _paused, 1) == 0) Interlocked.Increment(ref _pauses);
    }

    public bool Resume(int round, long now, uint tick)
    {
        lock (_pauseGate) return ResumeLocked(round, now, tick);
    }

    private bool ResumeLocked(int round, long now, uint tick)
    {
        if (round <= _closed || !Paused || _fault.Length > 0 || Backlog > Capacity / 4 || _pool.IsEmpty) return false;
        Flush();
        if (Backlog > Capacity / 4) return false;
        var start = Math.Max(_roundStart, Interlocked.Exchange(ref _pauseAt, 0));
        Interlocked.Add(ref _pausedMs, Math.Max(0, now - start));
        Volatile.Write(ref _paused, 0);
        return TryWrite(round, new(start, tick, TraceKind.Gap, Detail: "Запись приостановлена")) &&
               TryWrite(round, new(now, tick, TraceKind.Resume, Detail: "Восстановление состояния"));
    }

    public void Flush()
    {
        if (_page == null) return;
        Interlocked.Add(ref _accepted, _page.Used);
        _page.QueuedAt = Environment.TickCount64;
        _peak = Math.Max(_peak, Interlocked.Increment(ref _queued));
        _queue.Writer.TryWrite(_page);
        _page = null;
    }

    internal void BeginRound(long now)
    {
        lock (_pauseGate)
        {
            _roundStart = now;
            if (Paused) Interlocked.Exchange(ref _pauseAt, now);
        }
    }

    public void CloseRound(int round, long now) => FinishRound(round, now, true);

    internal void FinishRound(int round, long now, bool publish)
    {
        Flush();
        if (round <= _closed || _completed != 0) return;
        lock (_pauseGate)
        {
            var start = Interlocked.Exchange(ref _pauseAt, 0);
            if (start > 0) Interlocked.Add(ref _pausedMs, Math.Max(0, now - start));
            if (_fault.Length == 0) Volatile.Write(ref _paused, 0);
            else Interlocked.Exchange(ref _pauseAt, now);
            if (publish) Volatile.Write(ref _closed, round);
            _queue.Writer.TryWrite(new Page(true) { Round = round, End = start, Publish = publish });
        }
    }

    public void Complete()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0) return;
        Flush();
        _queue.Writer.TryComplete();
        _coldStop.Cancel();
        _stop.CancelAfter(TimeSpan.FromSeconds(30));
    }

    internal bool Drain(TimeSpan timeout)
    {
        Complete();
        try
        {
            if (_writer.Wait(timeout)) return Unconfirmed == 0;
            _stop.Cancel();
        }
        catch (AggregateException ex) { _fault = ex.GetBaseException().GetType().Name; }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        Complete();
        await _writer.ConfigureAwait(false);
        await _cold.ConfigureAwait(false);
        _coldStop.Dispose();
        _stop.Dispose();
    }

    public static string FileName(string root, int round) => Path.Combine(root, $"trace-{round:D8}.db");

    internal static SqliteConnection Open(string path, bool write)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly,
            DefaultTimeout = 2,
        }.ToString());
        try
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA application_id";
            const long archiveId = 0x444C5250; // DLRP
            var owner = (long)cmd.ExecuteScalar()!;
            if (owner != archiveId)
            {
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_schema";
                if (!write || owner != 0 || (long)cmd.ExecuteScalar()! != 0)
                    throw new InvalidDataException("Файл не является архивом реконструкции.");
                cmd.CommandText = $"PRAGMA auto_vacuum=INCREMENTAL; PRAGMA application_id={archiveId}";
                cmd.ExecuteNonQuery();
            }
            cmd.CommandText = write ? """
                PRAGMA auto_vacuum=INCREMENTAL; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;
                PRAGMA wal_autocheckpoint=1024; PRAGMA user_version=1;
                CREATE TABLE IF NOT EXISTS blocks(id INTEGER PRIMARY KEY, first INTEGER, last INTEGER, data BLOB, path BLOB, reduced INTEGER DEFAULT 0);
                CREATE INDEX IF NOT EXISTS time_idx ON blocks(last);
                CREATE INDEX IF NOT EXISTS removable_paths ON blocks(id) WHERE path IS NOT NULL;
                CREATE TABLE IF NOT EXISTS snapshots(block INTEGER PRIMARY KEY, at INTEGER, data BLOB);
                CREATE TABLE IF NOT EXISTS areas(map INTEGER,x INTEGER,y INTEGER,block INTEGER,PRIMARY KEY(map,x,y,block)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS refs(entity INTEGER,block INTEGER,PRIMARY KEY(entity,block)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS names(entity INTEGER PRIMARY KEY,name TEXT,account TEXT,at INTEGER,search TEXT);
                CREATE INDEX IF NOT EXISTS user_idx ON names(account);
                CREATE TABLE IF NOT EXISTS aliases(a INTEGER,b INTEGER,PRIMARY KEY(a,b)) WITHOUT ROWID;
                CREATE INDEX IF NOT EXISTS alias_reverse ON aliases(b);
                """ : "PRAGMA query_only=ON;";
            cmd.ExecuteNonQuery();
            if (write)
            {
                cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('names') WHERE name='prototype'";
                if ((long)cmd.ExecuteScalar()! == 0)
                {
                    cmd.CommandText = "ALTER TABLE names ADD COLUMN prototype TEXT; ALTER TABLE names ADD COLUMN shape INTEGER;";
                    cmd.ExecuteNonQuery();
                }
            }
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    internal bool Reserve()
    {
        if (Storage != null) return Storage.MeasureActive();
        if (_reserveCheck != null) return _reserveCheck();
        return HasSpace(_root);
    }

    internal static bool HasSpace(string root, long extra = 0) => Headroom(root) > extra;

    internal static long Headroom(string root)
    {
        var drive = DriveInfo.GetDrives().Where(d =>
            (root + Path.DirectorySeparatorChar).StartsWith(d.RootDirectory.FullName.TrimEnd(Path.DirectorySeparatorChar) +
                Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            .MaxBy(d => d.Name.Length);
        return drive != null && drive.IsReady
            ? drive.AvailableFreeSpace - (long)(drive.TotalSize * .15) - 64_000_000L : long.MinValue;
    }

    private void Measure(long started, int count)
    {
        var now = Environment.TickCount64;
        var elapsed = now - started;
        Interlocked.Exchange(ref _writeMs, elapsed);
        if (elapsed > MaxWriteMs) Interlocked.Exchange(ref _maxWriteMs, elapsed);
        if (_rateAt == 0) _rateAt = started;
        _rateCount += count;
        if (now - _rateAt < 1000) return;
        Interlocked.Exchange(ref _rate, _rateCount * 1000 / (now - _rateAt));
        _rateCount = 0;
        _rateAt = now;
    }

    private async Task Run()
    {
        SqliteConnection? db = null;
        var round = -1;
        var nextMaintenance = 0L;
        var nextReserve = 0L;
        var isolated = -1;
        try
        {
            await foreach (var page in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                if (!page.Closing) Interlocked.Decrement(ref _queued);
                var started = Environment.TickCount64;
                if (!page.Closing) Interlocked.Exchange(ref _waitMs, started - page.QueuedAt);
                if (page.Round != round || page.Closing)
                {
                    await Snapshots.Stop().ConfigureAwait(false);
                    if (page.Round != round)
                    {
                        db?.Dispose();
                        db = null;
                        round = page.Round;
                        Storage?.ClosedThrough(round - 1);
                    }
                }
                var source = FileName(_root, round);
                var data = page;
                if (page.Closing && page.End > 0)
                {
                    data = new Page { Used = 1, Round = round, End = page.End };
                    data.Rows[0] = new(page.End, 0, TraceKind.Gap, Detail: "Запись прервана до конца раунда");
                }
                long savedBlock = 0;
                while (data.Used > 0)
                {
                    _stop.Token.ThrowIfCancellationRequested();
                    try
                    {
                        if (round == isolated)
                        {
                            if (!Reserve()) throw new ReserveException();
                            TraceRecovery.Save(source, data);
                            if (!page.Closing) Interlocked.Add(ref _deferred, page.Used);
                            break;
                        }
                        if (db == null)
                        {
                            if (!Directory.Exists(_root)) throw new DirectoryNotFoundException();
                            if (!Reserve()) throw new ReserveException();
                            TraceRecovery.Restore(source, _stop.Token);
                            db = Open(source, true);
                            nextMaintenance = 0;
                            nextReserve = Environment.TickCount64 + 1000;
                        }
                        if (data.End >= nextMaintenance)
                        {
                            if (Storage == null) Maintain(db, round);
                            else
                            {
                                Interlocked.Exchange(ref _bytes, DatabaseSize(source));
                            }
                            nextMaintenance = data.End + 15000;
                        }
                        if (Environment.TickCount64 >= nextReserve)
                        {
                            if (!Reserve()) throw new ReserveException();
                            nextReserve = Environment.TickCount64 + 1000;
                        }
                        savedBlock = Store(db, data);
                        Interlocked.Exchange(ref _commitMs, data.CommitMs);
                        if (!page.Closing)
                        {
                            Interlocked.Add(ref _committed, page.Used);
                            Interlocked.Exchange(ref _committedAt, page.End);
                            if (page.Checkpoint > 0) Interlocked.Exchange(ref _savedCheckpoint, page.Checkpoint);
                            Measure(started, page.Used);
                        }
                        _fault = "";
                        break;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        db?.Dispose();
                        db = null;
                        // Never let an inaccessible volume masquerade as an isolated bad database.
                        if (Storage != null && round != isolated && (round <= Volatile.Read(ref _closed) || _completed != 0)
                            && e is not (ReserveException or DirectoryNotFoundException or
                                SqliteException { SqliteErrorCode: 10 or 13 }) && File.Exists(source))
                        {
                            isolated = round;
                            continue;
                        }
                        lock (_pauseGate)
                        {
                            _fault = e switch
                            {
                                ReserveException => "Достигнут резерв диска 15% + 64 МБ",
                                DirectoryNotFoundException => "Каталог записи недоступен",
                                SqliteException sql => $"SQLite {sql.SqliteErrorCode}/{sql.SqliteExtendedErrorCode}",
                                IOException => $"Ошибка ввода-вывода ({e.HResult})",
                                _ => e.GetType().Name,
                            };
                            Pause(Math.Max(_roundStart, Math.Max(data.End, Interlocked.Read(ref _last))));
                        }
                        await Task.Delay(_completed != 0 ? 250 : 1000, _stop.Token).ConfigureAwait(false);
                    }
                }
                if (page.Closing)
                {
                    db?.Dispose();
                    db = null;
                    if (page.Publish) Storage?.ClosedThrough(round);
                    _fault = "";
                    continue;
                }
                // Schedule derived work outside the retry loop for the committed page.
                if (savedBlock > 0 && _completed == 0) Snapshots.Committed(source, savedBlock, page.End);
                Array.Clear(page.Rows, 0, page.Used);
                page.Used = page.Chars = 0;
                page.Checkpoint = 0;
                page.Token = null;
                _pool.Enqueue(page);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally
        {
            _coldStop.Cancel();
            await Snapshots.Stop().ConfigureAwait(false);
            db?.Dispose();
            while (_queue.Reader.TryRead(out var remaining))
                if (!remaining.Closing) Interlocked.Decrement(ref _queued);
            Interlocked.Exchange(ref _lost, Unconfirmed);
        }
    }

    internal static long DatabaseSize(string name)
    {
        var size = new FileInfo(name).Length;
        foreach (var suffix in new[] { "-wal", "-shm" })
            if (new FileInfo(name + suffix) is { Exists: true } file) size += file.Length;
        return size;
    }

    private sealed class ReserveException : IOException;

    internal static long Store(SqliteConnection db, Page page, string? receipt = null)
    {
        var rows = new ArraySegment<TraceFact>(page.Rows, 0, page.Used);
        var first = rows[0].Time;
        var refs = new HashSet<long>();
        var areas = new HashSet<(int Map, int X, int Y)>();
        var data = TraceCodec.Encode(rows.Where(r => !r.Path), first);
        object paths = rows.Any(r => r.Path)
            ? TraceCodec.Encode(rows.Select((r, i) => r with { Count = i }).Where(r => r.Path), first)
            : DBNull.Value;
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        if (receipt != null)
        {
            cmd.CommandText = "INSERT OR IGNORE INTO recovered VALUES($token)";
            cmd.Parameters.AddWithValue("$token", receipt);
            if (cmd.ExecuteNonQuery() == 0) return 0;
            cmd.Parameters.Clear();
        }
        cmd.CommandText = "INSERT INTO blocks(first,last,data,path) VALUES($a,$b,$d,$p); SELECT last_insert_rowid()";
        cmd.Parameters.AddWithValue("$a", first); cmd.Parameters.AddWithValue("$b", page.End);
        cmd.Parameters.AddWithValue("$d", data);
        cmd.Parameters.AddWithValue("$p", paths);
        var block = (long)cmd.ExecuteScalar()!;
        cmd.Parameters.Clear();
        cmd.CommandText = """
            INSERT INTO names(entity,name,account,at,search,prototype,shape) VALUES($e,$n,$u,$t,$s,$p,$k)
            ON CONFLICT(entity) DO UPDATE SET prototype=coalesce(excluded.prototype,prototype),
                shape=coalesce(excluded.shape,shape),name=coalesce(excluded.name,name),account=coalesce(excluded.account,account),search=CASE WHEN instr(search,excluded.search)>0 THEN search ELSE substr(search || ' ' || excluded.search,1,512) END;
            """;
        var search = cmd.Parameters.Add("$s", SqliteType.Text);
        var e = cmd.Parameters.Add("$e", SqliteType.Integer); var n = cmd.Parameters.Add("$n", SqliteType.Text);
        var u = cmd.Parameters.Add("$u", SqliteType.Text); var t = cmd.Parameters.Add("$t", SqliteType.Integer);
        var proto = cmd.Parameters.Add("$p", SqliteType.Text);
        var shape = cmd.Parameters.Add("$k", SqliteType.Integer);
        cmd.Prepare();
        foreach (var r in rows)
        {
            if (r.Path || r.Geometry) continue;
            if (r.WorldEvent) areas.Add((r.Map, TraceFact.Region(r.X), TraceFact.Region(r.Y)));
            if (r.Kind is TraceKind.Gap or TraceKind.Resume) refs.Add(0);
            if (r.Subject > 0) refs.Add(r.Subject);
            if (r.Actor > 0) refs.Add(r.Actor);
            if (r.TargetEntity > 0) refs.Add(r.TargetEntity);
            if (r.SourceEntity > 0) refs.Add(r.SourceEntity);
            // Positive keys are ECS ids, negative keys are operation groups.
            if (r.Link > 0) refs.Add(-r.Link);
            if (r.Related > 0) refs.Add(-r.Related);
            if (r.Kind is TraceKind.Spawn or TraceKind.Grid or TraceKind.Attach)
            {
                proto.Value = (object?)r.Prototype ?? DBNull.Value;
                shape.Value = r.Kind == TraceKind.Attach ? DBNull.Value : r.Count;
                search.Value = (r.Detail ?? "").ToLowerInvariant();
                e.Value = r.Subject; n.Value = r.Kind == TraceKind.Attach ? DBNull.Value : (object?)r.Detail ?? DBNull.Value;
                u.Value = r.User == default ? DBNull.Value : r.User.ToString("N"); t.Value = r.Time;
                cmd.ExecuteNonQuery();
            }
            if (r.Kind == TraceKind.Alias && r.Subject > 0 && r.Target > 0)
            {
                using var alias = db.CreateCommand(); alias.Transaction = tx;
                alias.CommandText = "INSERT OR IGNORE INTO aliases VALUES($a,$b)";
                alias.Parameters.AddWithValue("$a", r.Subject); alias.Parameters.AddWithValue("$b", r.Target);
                alias.ExecuteNonQuery();
            }
        }
        cmd.Parameters.Clear();
        cmd.CommandText = "INSERT INTO refs VALUES($e,$b)";
        cmd.Parameters.AddWithValue("$b", block); e = cmd.Parameters.Add("$e", SqliteType.Integer); cmd.Prepare();
        foreach (var id in refs) { e.Value = id; cmd.ExecuteNonQuery(); }
        if (areas.Count > 0)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT INTO areas VALUES($m,$x,$y,$b)";
            cmd.Parameters.AddWithValue("$b", block);
            var map = cmd.Parameters.Add("$m", SqliteType.Integer);
            var x = cmd.Parameters.Add("$x", SqliteType.Integer);
            var y = cmd.Parameters.Add("$y", SqliteType.Integer);
            cmd.Prepare();
            foreach (var region in areas)
            {
                map.Value = region.Map;
                x.Value = region.X;
                y.Value = region.Y;
                cmd.ExecuteNonQuery();
            }
        }
        var commit = Environment.TickCount64;
        tx.Commit();
        page.CommitMs = Environment.TickCount64 - commit;
        return block;
    }

    private void Maintain(SqliteConnection db, int current)
    {
        var files = new DirectoryInfo(_root).EnumerateFiles("trace-*.db").Where(f =>
            f.Name == Path.GetFileName(FileName(_root, current)) ||
            (int.TryParse(f.Name.AsSpan(6, f.Name.Length - 9), out var n) && n > 0 && f.FullName == FileName(_root, n)))
            .OrderBy(f => f.LastWriteTimeUtc).ToArray();
        long Size(FileInfo f) => new[] { "", "-wal", "-shm" }.Sum(s => new FileInfo(f.FullName + s) is { Exists: true } fi ? fi.Length : 0L);
        var bytes = files.Sum(Size);
        foreach (var file in files)
        {
            if (bytes <= _limit) break;
            if (file.FullName == FileName(_root, current) || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            try { using var owned = Open(file.FullName, false); }
            catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            var size = Size(file);
            foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(file.FullName + suffix);
            bytes -= size;
        }
        if (bytes > _limit)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                UPDATE blocks SET path=NULL,reduced=1 WHERE id IN (SELECT id FROM blocks WHERE path IS NOT NULL ORDER BY id LIMIT 256);
                PRAGMA incremental_vacuum(4096);
                """;
            cmd.ExecuteNonQuery();
        }
        Interlocked.Exchange(ref _bytes, bytes);
    }
}
