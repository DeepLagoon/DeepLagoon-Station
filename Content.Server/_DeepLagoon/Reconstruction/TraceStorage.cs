using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.Reconstruction;

/// <summary>One worker per instance. Only the SQLite writer may advance the closed-round watermark.
/// The game thread and the active writer never wait for the HDD or for reviewers.</summary>
internal sealed class TraceStorage
{
    private readonly string _active, _cold;
    private readonly long _limit;
    private readonly Func<string, bool>? _space;
    private readonly SemaphoreSlim _wake = new(0, 1);
    // Pins live for the duration of a query. An exclusive operation never waits behind a
    // reviewer: skip this round and wake the worker when the last pin is released.
    private readonly object _gate = new();
    private readonly Dictionary<int, int> _pins = new();
    private readonly HashSet<int> _retry = new();
    private readonly object _cacheGate = new();
    private int _users;
    private int _sweeping;
    private long _activeFree = long.MinValue, _coldFree = long.MinValue;
    private long _evicted;
    private readonly Dictionary<int, (long Size, DateTime Write)> _verified = new();
    internal sealed record Waiting(int Count, long Bytes, DateTime Oldest, int Failed);
    internal volatile Waiting Pending = new(0, 0, default, 0);
    internal long ActiveFree => Interlocked.Read(ref _activeFree);
    internal long ColdFree => Interlocked.Read(ref _coldFree);
    internal long Evicted => Interlocked.Read(ref _evicted);
    internal int LastEvicted => Volatile.Read(ref _lastEvicted);
    private int _lastEvicted;
    private readonly Func<string, long>? _headroom;
    internal Action<string, string>? Publish;
    private int _closed, _cached;
    private long _bytes;
    private volatile string _fault = "";
    private volatile int _packing, _loading;

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    private Lease Pin(int round, CancellationToken token)
    {
        lock (_gate)
        {
            while (_pins.GetValueOrDefault(round) < 0)
            {
                token.ThrowIfCancellationRequested();
                Monitor.Wait(_gate, 100);
            }
            token.ThrowIfCancellationRequested();
            _pins[round] = _pins.GetValueOrDefault(round) + 1;
            return new(this, round);
        }
    }

    private Lease? TryExclusive(int round)
    {
        lock (_gate)
        {
            if (_pins.ContainsKey(round))
            {
                _retry.Add(round);
                return null;
            }
            _pins[round] = -1;
            return new(this, round);
        }
    }

    private sealed class Lease(TraceStorage owner, int round) : IDisposable
    {
        public bool Cached;
        public void Dispose()
        {
            if (Cached)
            {
                lock (owner._cacheGate)
                {
                    owner._users--;
                    Monitor.PulseAll(owner._cacheGate);
                }
            }
            lock (owner._gate)
            {
                if (owner._pins[round] > 1) owner._pins[round]--;
                else
                {
                    owner._pins.Remove(round);
                    if (owner._retry.Remove(round)) owner.Wake();
                    Monitor.PulseAll(owner._gate);
                }
            }
        }
    }

    public long Bytes => Interlocked.Read(ref _bytes);
    public string Fault => _fault;
    public int Packing => _packing;
    public int Loading => _loading;
    private string Cache => Path.Combine(_active, "review-cache.db");

    internal TraceStorage(string active, string cold, long limit, Func<string, bool>? space = null,
        Func<string, long>? headroom = null)
    {
        _active = Path.TrimEndingDirectorySeparator(Path.GetFullPath(active));
        _cold = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cold));
        if (string.Equals(_active, _cold, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Для активного раунда и архива нужны разные каталоги.");
        _limit = limit;
        _space = space;
        _headroom = headroom;
    }

    internal static string Packed(string root, int round) => TraceArchive.FileName(root, round) + ".dlra";

    public void ClosedThrough(int round)
    {
        if (round <= Volatile.Read(ref _closed)) return;
        Volatile.Write(ref _closed, round);
        Wake();
    }

    public async Task Run(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await _wake.WaitAsync(TimeSpan.FromMinutes(1), stop).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                try
                {
                    Sweep(Volatile.Read(ref _closed), stop);
                    _fault = "";
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _fault = e is InvalidDataException ? e.Message : $"Архив HDD недоступен ({e.GetType().Name})";
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private long Free(string root) => _headroom?.Invoke(root) ??
        (_space == null ? TraceArchive.Headroom(root) : _space(root) ? long.MaxValue : long.MinValue);

    internal bool MeasureActive()
    {
        var free = Free(_active);
        Interlocked.Exchange(ref _activeFree, free);
        return free > 0;
    }

    private void CheckSpace(string root, long extra = 0, CancellationToken stop = default)
    {
        var free = Free(root);
        if (root == _active)
        {
            Interlocked.Exchange(ref _activeFree, free);
            if (free <= extra) throw new InvalidDataException("Для распаковки недостаточно места на NVMe.");
            return;
        }
        Interlocked.Exchange(ref _coldFree, free);
        // Only actual space pressure during streaming justifies eviction below the limit.
        // Never translate a failed disk probe into permission to delete files.
        if (free != long.MinValue && free <= extra)
            Rotate(_sweeping, stop, extra);
        if (ColdFree <= extra) throw new InvalidDataException("Недостаточно места на HDD для переноса.");
    }

    private static bool Regular(string path) => (File.GetAttributes(path) &
        (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static bool Owned(string file)
    {
        if (!Regular(file)) return false;
        try { using var db = TraceArchive.Open(file, false); return true; }
        catch (InvalidDataException) { return false; }
        catch (SqliteException e) when (e.SqliteErrorCode == 26) { return false; } // SQLITE_NOTADB
    }

    private static int Round(FileInfo file, bool packed)
    {
        var name = file.Name;
        if (!name.StartsWith("trace-", StringComparison.Ordinal) || name.IndexOf('.') is not > 6 ||
            !int.TryParse(name.AsSpan(6, name.IndexOf('.') - 6), out var id) || id <= 0 ||
            (file.Attributes & FileAttributes.ReparsePoint) != 0) return 0;
        var canonical = TraceArchive.FileName(file.DirectoryName!, id) + (packed ? ".dlra" : "");
        return canonical == file.FullName ? id : 0;
    }

    private IEnumerable<(FileInfo File, int Id)> Sources(string root, int closed) =>
        new DirectoryInfo(root).EnumerateFiles("trace-*.db")
            .Select(f => (File: f, Id: Round(f, false)))
            .Where(x => x.Id > 0 && x.Id <= closed)
            .OrderBy(x => x.Id);

    internal void Sweep(int closed, CancellationToken stop)
    {
        if (closed <= 0) return;
        _sweeping = closed;
        if (!Directory.Exists(_active)) throw new DirectoryNotFoundException();
        var online = Directory.Exists(_cold);
        // A crash mid-unpack can strand gigabytes on the hot volume before the next request.
        lock (_cacheGate)
        {
            if (_loading == 0) CleanAttempts(_active, true);
        }
        Exception? error = null;
        var failed = 0;
        var waiting = new List<FileInfo>();
        if (online)
        {
            CleanAttempts(_cold, false);
            Interlocked.Exchange(ref _coldFree, Free(_cold));
        }
        else Interlocked.Exchange(ref _coldFree, long.MinValue);
        foreach (var root in online ? new[] { _active, _cold } : new[] { _active })
        {
            foreach (var (file, id) in Sources(root, closed))
            {
                stop.ThrowIfCancellationRequested();
                var source = file.FullName;
                var managed = true;
                try
                {
                    _packing = id;
                    if (File.Exists(TraceRecovery.Name(source)))
                    {
                        using var repair = TryExclusive(id);
                        if (repair == null) continue;
                        CheckSpace(_active);
                        TraceRecovery.Restore(source, stop);
                    }
                    managed = Owned(source);
                    if (!managed || root == _cold && File.Exists(TraceRecovery.Name(TraceArchive.FileName(_active, id)))) continue;
                    if (online) Pack(source, id, stop);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    if (error == null) { error = e; failed = id; }
                }
                finally
                {
                    _packing = 0;
                    file.Refresh();
                    if (managed && file.Exists) waiting.Add(file);
                }
            }
        }
        Pending = new(waiting.Count, waiting.Sum(f => f.Length), waiting.Count == 0 ? default :
            waiting.Min(f => f.LastWriteTimeUtc), failed);
        if (!online) throw new DirectoryNotFoundException();
        Rotate(closed, stop);
        if (error != null) throw new InvalidDataException($"Раунд №{failed} · " +
            (error is InvalidDataException ? error.Message : error.GetType().Name), error);
    }

    private void Rotate(int closed, CancellationToken stop, long? required = null)
    {
        var archives = new DirectoryInfo(_cold).EnumerateFiles("trace-*.db.dlra")
            .Select(f => (File: f, Id: Round(f, true)))
            .Where(x => x.Id > 0 && x.Id <= closed && Recognized(x.File.FullName, x.Id))
            .OrderBy(x => x.Id).ToArray();
        var bytes = archives.Sum(x => x.File.Length);
        // Do not count a corrupt newest file as the last good copy during eviction.
        var protectedId = 0;
        foreach (var (file, id) in archives.SkipLast(1))
        {
            stop.ThrowIfCancellationRequested();
            if (required == null ? bytes <= _limit : ColdFree > required.Value || ColdFree == long.MinValue) break;
            var hot = TraceArchive.FileName(_active, id);
            var old = TraceArchive.FileName(_cold, id);
            if (File.Exists(hot) || File.Exists(old) || File.Exists(TraceRecovery.Name(hot))) continue;
            using var pin = TryExclusive(id);
            if (pin == null || !Recognized(file.FullName, id)) continue;
            if (protectedId == 0)
            {
                foreach (var candidate in archives.Reverse())
                {
                    if (!Verified(candidate.File, candidate.Id, stop)) continue;
                    protectedId = candidate.Id;
                    break;
                }
            }
            if (id >= protectedId) break;
            if (!Verified(file, id, stop)) continue;
            var size = file.Length;
            File.Delete(file.FullName);
            _verified.Remove(id);
            bytes -= size;
            if (required != null)
            {
                Volatile.Write(ref _lastEvicted, id);
                Interlocked.Increment(ref _evicted);
                Interlocked.Exchange(ref _coldFree, Free(_cold));
            }
            lock (_cacheGate)
            {
                if (_loading == 0 && _cached == id) DropCache();
            }
        }
        Interlocked.Exchange(ref _bytes, bytes);
    }

    private bool Verified(FileInfo file, int id, CancellationToken stop)
    {
        var stamp = (file.Length, file.LastWriteTimeUtc);
        if (_verified.TryGetValue(id, out var saved) && stamp == saved) return true;
        try
        {
            Unpack(file.FullName, id, Stream.Null, stop);
            _verified[id] = stamp;
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    private static string Attempt(string file) => $"{file}.dl-work-{Guid.NewGuid():N}.partial";

    // This namespace is reserved for attempts by the sole packer / cache loader.
    // In particular, leave arbitrary legacy .partial files and symlinks alone.
    private void CleanAttempts(string root, bool cache)
    {
        var pattern = cache ? "review-cache.db.dl-work-*.partial" : "trace-*.db.dlra.dl-work-*.partial";
        foreach (var file in new DirectoryInfo(root).EnumerateFiles(pattern))
        {
            var name = file.Name;
            var split = name.LastIndexOf(".dl-work-", StringComparison.Ordinal);
            if (split <= 0 || !name.EndsWith(".partial", StringComparison.Ordinal) ||
                name.Length != split + 9 + 32 + 8 || !Guid.TryParseExact(name.AsSpan(split + 9, 32), "N", out _) ||
                !Regular(file.FullName)) continue;
            if (cache ? name[..split] != "review-cache.db" :
                !int.TryParse(name.AsSpan(6, name.IndexOf('.') - 6), out var id) ||
                name[..split] != Path.GetFileName(Packed(root, id))) continue;
            // An inaccessible orphan must not block a fresh attempt with a different name.
            try { file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // DLRA v1: magic, round (int32), original bytes (int64), SHA-256, one Brotli stream.
    private const int Magic = 0x01414C44;
    private const int Chunk = 256 * 1024;
    private static (long Size, byte[] Hash) Header(Stream input, int round)
    {
        using var r = new BinaryReader(input, System.Text.Encoding.UTF8, true);
        if (r.ReadInt32() != Magic || r.ReadInt32() != round)
            throw new InvalidDataException("Неверный формат архива реконструкции.");
        var size = r.ReadInt64();
        var hash = r.ReadBytes(32);
        if (size <= 0 || hash.Length != 32) throw new InvalidDataException("Неполный архив реконструкции.");
        return (size, hash);
    }

    private static bool Recognized(string path, int round)
    {
        try
        {
            if (!Regular(path)) return false;
            using var f = File.OpenRead(path);
            Header(f, round);
            return true;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException) { return false; }
    }

    private byte[] Transfer(Stream input, Stream output, long size, string? target, CancellationToken stop)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Chunk];
        long nextCheck = 0;
        for (long copied = 0; copied < size;)
        {
            stop.ThrowIfCancellationRequested();
            if (target != null && copied >= nextCheck)
            {
                CheckSpace(target, Math.Min(size - copied, 32L * 1024 * 1024), stop);
                nextCheck = copied + 32 * 1024 * 1024;
            }
            var count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, size - copied));
            if (count == 0) throw new InvalidDataException("Архив реконструкции оборван.");
            hash.AppendData(buffer, 0, count);
            output.Write(buffer, 0, count);
            copied += count;
        }
        if (input.ReadByte() != -1) throw new InvalidDataException("Размер архива реконструкции изменился.");
        return hash.GetHashAndReset();
    }

    private byte[] Unpack(string path, int round, Stream output, CancellationToken stop)
    {
        using var file = File.OpenRead(path);
        var (size, expected) = Header(file, round);
        if (output != Stream.Null) CheckSpace(_active, size);
        using var zip = new BrotliStream(file, CompressionMode.Decompress);
        var actual = Transfer(zip, output, size, output == Stream.Null ? null : _active, stop);
        if (!actual.SequenceEqual(expected)) throw new InvalidDataException("Контрольная сумма архива не совпала.");
        return actual;
    }

    // Reserve against the actual compressed bytes, not a pessimistic estimate of the raw
    // database size. Probe at most every 32 MiB while there is plenty of space.
    private sealed class PackedOutput(TraceStorage owner, FileStream file, CancellationToken stop) : Stream
    {
        private long _remaining;
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_remaining < buffer.Length)
            {
                file.Flush();
                owner.CheckSpace(owner._cold, buffer.Length, stop);
                _remaining = Math.Min(32L * 1024 * 1024, owner.ColdFree - 1);
            }
            file.Write(buffer);
            _remaining -= buffer.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush() => file.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private void Pack(string source, int round, CancellationToken stop)
    {
        lock (_gate)
        {
            if (_pins.ContainsKey(round)) { _retry.Add(round); return; }
        }
        var final = Packed(_cold, round);
        var temp = Attempt(final);
        // Never archive just the main file of a database with outstanding WAL transactions.
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = source, Pooling = false, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 2 }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            if (Convert.ToInt64(command.ExecuteScalar()) != 0) throw new IOException("WAL занят");
        }
        var wal = source + "-wal";
        if (File.Exists(wal) && new FileInfo(wal).Length != 0) throw new IOException("WAL не пуст");
        var exists = File.Exists(final);
        if (exists && !Recognized(final, round)) throw new InvalidDataException("Конфликт имён архивов.");
        var created = false;
        try
        {
            byte[] digest;
            using (var input = File.OpenRead(source))
            {
                if (exists)
                    digest = Transfer(input, Stream.Null, input.Length, null, stop);
                else
                {
                    CheckSpace(_cold, 48, stop);
                    using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    created = true;
                    using var header = new BinaryWriter(file, System.Text.Encoding.UTF8, true);
                    header.Write(Magic);
                    header.Write(round);
                    header.Write(input.Length);
                    header.Write(new byte[32]);
                    using (var output = new PackedOutput(this, file, stop))
                    using (var zip = new BrotliStream(output, CompressionLevel.Fastest, true))
                        digest = Transfer(input, zip, input.Length, null, stop);
                    file.Position = 16;
                    file.Write(digest);
                    file.Flush(true);
                }
            }
            var actual = Unpack(exists ? final : temp, round, Stream.Null, stop);
            if (!digest.SequenceEqual(actual)) throw new InvalidDataException("Архив раунда отличается от исходника.");
            stop.ThrowIfCancellationRequested();
            using var pin = TryExclusive(round);
            if (pin == null) return;
            if (!exists) (Publish ?? TraceDurability.Publish)(temp, final);
            else
            {
                using var durable = new FileStream(final, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                durable.Flush(true);
                TraceDurability.SyncDirectory(_cold);
            }
            stop.ThrowIfCancellationRequested();
            if (File.Exists(wal) && new FileInfo(wal).Length != 0) throw new IOException("WAL изменился");
            var verified = new FileInfo(final);
            _verified[round] = (verified.Length, verified.LastWriteTimeUtc);
            File.Delete(source);
            File.Delete(wal);
            File.Delete(source + "-shm");
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }

    private void DropCache()
    {
        _cached = 0;
        if (!File.Exists(Cache)) return;
        if (!Owned(Cache)) throw new InvalidDataException("Каталог кэша занят посторонним файлом.");
        File.Delete(Cache);
        File.Delete(Cache + "-shm");
        File.Delete(Cache + "-wal");
    }

    internal IDisposable Review(int round, CancellationToken token, out string pathToRead)
    {
        var lease = Pin(round, token);
        try
        {
            pathToRead = TraceArchive.FileName(_active, round);
            if (File.Exists(TraceRecovery.Name(pathToRead)))
                throw new InvalidDataException($"Раунд №{round} ожидает восстановления.");
            if (File.Exists(pathToRead)) return lease;
            pathToRead = TraceArchive.FileName(_cold, round);
            if (File.Exists(pathToRead)) return lease;
            var path = Packed(_cold, round);
            if (!File.Exists(path)) return lease;
            if (!Regular(path)) throw new InvalidDataException("Неверный файл архива.");
            pathToRead = Cache;
            lock (_cacheGate)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (_loading == 0 && _cached == round && File.Exists(Cache))
                    {
                        _users++;
                        lease.Cached = true;
                        return lease;
                    }
                    if (_users == 0 && _loading == 0) break;
                    Monitor.Wait(_cacheGate, 100);
                }
                _loading = round;
            }

            try
            {
                CleanAttempts(_active, true);
                DropCache();
                var temp = Attempt(Cache);
                var created = false;
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created = true;
                        Unpack(path, round, file, token);
                        file.Flush(true);
                    }
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, Cache);
                    using (TraceArchive.Open(Cache, false)) { }
                    lock (_cacheGate)
                    {
                        _cached = round;
                        _users++;
                        lease.Cached = true;
                    }
                    return lease;
                }
                finally { if (created && File.Exists(temp)) File.Delete(temp); }
            }
            finally
            {
                lock (_cacheGate)
                {
                    _loading = 0;
                    Monitor.PulseAll(_cacheGate);
                }
            }
        }
        catch { lease.Dispose(); throw; }
    }
}
