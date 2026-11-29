using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Content.Server.Administration.Logs;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Moq;
using NUnit.Framework;
using Robust.Shared.Asynchronous;
using Robust.Shared.Log;
using Robust.Shared.Timing;

namespace Content.Tests.Server;

[TestFixture, NonParallelizable]
public sealed class AdminLogCacheRetentionTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Set(AdminLogManager manager, string name, object value)
        => typeof(AdminLogManager).GetField(name, Private)!.SetValue(manager, value);
    private static T Get<T>(AdminLogManager manager, string name)
        => (T) typeof(AdminLogManager).GetField(name, Private)!.GetValue(manager)!;
    private static Action<SharedAdminLog> Writer(AdminLogManager manager)
        => (Action<SharedAdminLog>) typeof(AdminLogManager).GetMethod("CacheLog", Private, null,
            [typeof(SharedAdminLog)], null)!.CreateDelegate(typeof(Action<SharedAdminLog>), manager);
    private static SharedAdminLog Record(int id, string message = "event")
        => new(id, default, LogImpact.Medium, DateTime.UnixEpoch.AddSeconds(id), message, []);
    private static AdminLogManager New(Mock<IServerDbManager> db = null, ConcurrentQueue<Action> mainCallbacks = null)
    {
        var manager = new AdminLogManager();
        Set(manager, "_db", (db ?? new Mock<IServerDbManager>()).Object);
        Set(manager, "_timing", new Mock<IGameTiming>().Object);
        Set(manager, "_sawmill", new Mock<ISawmill>().Object);
        Set(manager, "_queueMax", int.MaxValue);
        var tasks = new Mock<ITaskManager>();
        tasks.Setup(t => t.RunOnMainThread(It.IsAny<Action>())).Callback<Action>(callback =>
        {
            if (mainCallbacks != null) mainCallbacks.Enqueue(callback);
            else callback();
        });
        Set(manager, "_tasks", tasks.Object);
        manager.RoundStarting(219);
        manager.RunLevelChanged(GameRunLevel.InRound);
        return manager;
    }
    private static bool Search(AdminLogManager manager, LogFilter filter, out List<SharedAdminLog> results)
    {
        object[] args = [filter, null];
        var found = (bool) typeof(AdminLogManager).GetMethod("TrySearchCache", Private)!.Invoke(manager, args)!;
        results = (List<SharedAdminLog>) args[1];
        return found;
    }

    [Test]
    public void CountOverflowFallsBackForWholeRoundAndDoesNotRecreatePartialHistory()
    {
        var manager = New();
        var write = Writer(manager);
        for (var i = 1; i <= 50001; i++) write(Record(i));
        Assert.That(Search(manager, new() { Round = 219 }, out _), Is.False);
        for (var i = 50002; i < 51000; i++) write(Record(i));
        Assert.That(Search(manager, new() { Round = 219 }, out _), Is.False);
        manager.RoundStarting(220);
        write(Record(1, "new round"));
        Assert.That(Search(manager, new() { Round = 220 }, out var result), Is.True);
        Assert.That(result.Single().Message, Is.EqualTo("new round"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (AdminLogManager Manager, WeakReference Payload) OverflowMessageBudget()
    {
        var manager = New();
        var write = Writer(manager);
        var message = new string('x', 1024 * 1024);
        for (var i = 1; i <= 17; i++) write(Record(i, message));
        return (manager, new WeakReference(message));
    }

    [Test]
    public void LargeMessagesReleaseTheCacheBeforeTheRecordLimit()
    {
        var state = OverflowMessageBudget();
        Assert.That(Search(state.Manager, new() { Round = 219 }, out _), Is.False);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.That(state.Payload.IsAlive, Is.False);
        GC.KeepAlive(state.Manager);
    }

    [Test]
    public void SmallCompleteCacheKeepsPlayerSearchOrderingAndPagination()
    {
        var manager = New();
        var write = Writer(manager);
        var user = Guid.NewGuid();
        for (var i = 1; i <= 8; i++)
            write(Record(i, i % 2 == 0 ? "door opened" : "damage") with { Players = i >= 4 ? [user] : [] });
        var filter = new LogFilter { Round = 219, Search = "DOOR", AnyPlayers = [user],
            DateOrder = DateOrder.Descending, LogsSent = 1, Limit = 2 };
        Assert.That(Search(manager, filter, out var result), Is.True);
        Assert.That(result.Select(log => log.Id), Is.EqualTo(new[] { 6, 4 }));
    }

    private static async IAsyncEnumerable<SharedAdminLog> Rows(IEnumerable<SharedAdminLog> rows)
    {
        foreach (var row in rows) yield return row;
        await Task.CompletedTask;
    }

    [Test]
    public async Task DatabaseFallbackWaitsForInflightAndQueuedWritesOnTheMainThread()
    {
        var db = new Mock<IServerDbManager>(MockBehavior.Strict);
        var firstWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed = new List<SharedAdminLog>();
        var batches = 0;
        db.Setup(d => d.AddAdminLogs(It.IsAny<List<AdminLog>>())).Returns(async (List<AdminLog> batch) =>
        {
            if (++batches == 1) await firstWrite.Task;
            committed.AddRange(batch.Select(log => Record(log.Id, log.Message)));
        });
        var filter = new LogFilter { Round = 219, Search = "persisted", Limit = 2, LogsSent = 1 };
        db.Setup(d => d.GetAdminLogs(filter)).Returns(() => Rows(committed.ToArray()));
        var callbacks = new ConcurrentQueue<Action>();
        var manager = New(db, callbacks);
        // An absent complete cache forces the same database path as a budget overflow.
        Get<Dictionary<int, List<SharedAdminLog>>>(manager, "_roundsLogCache").Clear();
        var queue = Get<ConcurrentQueue<AdminLog>>(manager, "_logQueue");
        queue.Enqueue(new() { Id = 1, RoundId = 219, Message = "persisted first", Players = [] });
        var writing = (Task) typeof(AdminLogManager).GetMethod("TrySaveLogs", Private)!.Invoke(manager, null)!;
        queue.Enqueue(new() { Id = 2, RoundId = 219, Message = "persisted second", Players = [] });
        var reading = manager.All(filter);
        Assert.That(reading.IsCompleted, Is.False);
        Assert.That(callbacks.Count, Is.EqualTo(1), "The EUI worker must post its barrier to the main thread.");
        Assert.That(callbacks.TryDequeue(out var firstCallback), Is.True); firstCallback();
        Assert.That(batches, Is.EqualTo(1), "A read cannot start a competing write.");
        firstWrite.SetResult();
        await writing;
        // Continuations enqueue the second main-thread barrier asynchronously.
        for (var i = 0; i < 100 && callbacks.Count == 0; i++) await Task.Delay(1);
        Assert.That(callbacks.Count, Is.EqualTo(1));
        Assert.That(callbacks.TryDequeue(out var secondCallback), Is.True); secondCallback();
        var result = await reading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(result.Select(log => log.Id), Is.EqualTo(new[] { 1, 2 }));
        Assert.That(queue.IsEmpty, Is.True);
        Assert.That(batches, Is.EqualTo(2));
        db.Verify(d => d.GetAdminLogs(filter), Times.Once);
    }
}
