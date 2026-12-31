using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Server._DeepLagoon.Reconstruction;
using Content.Server.Administration.Managers;
using Content.Server.Administration.Logs;
using Content.Server.EUI;
using Content.Server.GameTicking;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Content.Shared.Damage;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Client.Administration.UI.Logs;
using Content.Client.Administration.UI.CustomControls;
using Robust.Shared.Timing;
using LogWindow = Content.Server.Administration.Logs.AdminLogsEui;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Administration;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Maths;
using TraceMap = Content.Client._DeepLagoon.Reconstruction.TraceMap;
using TraceTimeline = Content.Client._DeepLagoon.Reconstruction.TraceTimeline;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ReconstructionReviewTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const long Start = 1800000000000;
    private const int Round = 427;

    [Test]
    public async Task LogsOnlyInventoryAndFallbackUseRealAdminWindow()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
            { Destructive = true, DummyTicker = false, Connected = true, AdminLogsEnabled = true });
        var server = pair.Server;
        var admins = server.ResolveDependency<IAdminManager>();
        var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
        var host = pair.Player!;
        var folder = Directory.CreateTempSubdirectory("dl-item-log-");
        var system = server.EntMan.System<ReconstructionSystem>();
        var round = server.EntMan.System<GameTicker>().RoundId;
        var journal = (TraceArchive)null;
        var window = (LogWindow)null;
        AdminLogsControl Panel() => Descendants(ui.WindowRoot).OfType<AdminLogsControl>().SingleOrDefault();

        async Task WaitForText(string text)
        {
            for (var i = 0; i < 80; i++)
            {
                await pair.RunTicksSync(3);
                var found = false;
                await pair.Client.WaitPost(() => found = Panel() != null &&
                    Descendants(Panel()).OfType<Label>().Any(l => l.Text?.Contains(text) == true));
                if (found) return;
                await Task.Delay(10);
            }
            Assert.Fail("Admin Logs did not display " + text);
        }

        try
        {
            await using (var seed = new TraceArchive(folder.FullName, reserveCheck: () => true))
            {
                Assert.That(seed.TryWrite(round, new(Start, 1, TraceKind.Spawn, Subject: 5, Count: (int)TraceShape.Person, Detail: "Свидетель")), Is.True);
                seed.TryWrite(round, new(Start, 1, TraceKind.Spawn, Subject: 7, Count: (int)TraceShape.Item, Detail: "Тестовый меч"));
                seed.TryWrite(round, new(Start, 1, TraceKind.Insert, Subject: 7, Target: 5, Detail: "belt"));
                seed.TryWrite(round, new(Start, 1, TraceKind.Checkpoint));
            }
            await server.WaitAssertion(() =>
            {
                Assert.That(system.Journal, Is.Null);
                system.StartRecording(folder.FullName, 0, () => true);
                journal = system.Journal!;
                admins.PromoteHost(host);
                admins.GetAdminData(host)!.Flags = AdminFlags.Logs;
                Assert.That(system.Open(host, round), Is.False);
                var manager = server.ResolveDependency<EuiManager>();
                window = new LogWindow { InitialEntity = 5, InitialInventory = true };
                manager.OpenEui(window, host);
                window.HandleMessage(new AdminLogsEuiMsg.ReviewLog(round, Start, default, 5));
            });
            await WaitForText("Свидетель #5");
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(Panel().ReviewButton.Visible, Is.False);
                Assert.That(Descendants(ui.WindowRoot).OfType<TraceMap>(), Is.Empty);
                Press(Panel(), "История");
            });
            await WaitForText("Тестовый меч #7");
            await server.WaitPost(() =>
            {
                system.StopRecording();
                var logs = server.ResolveDependency<IAdminLogManager>();
                logs.Add(LogType.Pickup, $"Тестовый меч (7/n700, EnergySword)");
                logs.Add(LogType.Pickup, $"Другой меч (77/n777, EnergySword)");
            });
            await journal.Completion;
            await pair.Client.WaitPost(() => Press(Panel(), "Применить"));
            await WaitForText("неполные совпадения");
            await pair.Client.WaitAssertion(() =>
            {
                var panel = Panel();
                var fallback = Descendants(panel).OfType<RichTextLabel>().Select(l => l.GetMessage()).ToArray();
                Assert.That(fallback.Any(t => t?.Contains("(7/n700") == true), Is.True);
                Assert.That(fallback.Any(t => t?.Contains("(77/n777") == true), Is.False);
                Press(panel, "Общие логи");
                panel.LogSearch.SetText("друГОЙ ме", invokeEvent: true);
                // Integration ticks need not run the rendering loop. Advance the search debounce explicitly.
                typeof(AdminLogsControl).GetMethod("FrameUpdate", Private)!.Invoke(panel, new object[] { new FrameEventArgs(.5f) });
            });
            for (var i = 0; i < 80; i++)
            {
                await pair.RunTicksSync(3);
                var done = false;
                await pair.Client.WaitPost(() => done = Panel().LogStatus.Text == "");
                if (done) break;
                await Task.Delay(10);
            }
            await pair.Client.WaitAssertion(() =>
            {
                var logs = Descendants(Panel()).OfType<AdminLogLabel>().ToArray();
                Assert.That(logs, Has.Length.EqualTo(1));
                Assert.That(logs.Single().Log.Message, Does.Contain("Другой меч"));
            });
            await server.WaitPost(() => admins.DeAdmin(host));
            await pair.RunTicksSync(8);
            await pair.Client.WaitAssertion(() => Assert.That(Panel(), Is.Null));
        }
        finally
        {
            await server.WaitPost(() =>
            {
                if (window is { IsShutDown: false }) window.Close();
                if (journal != null && system.Journal == journal) system.StopRecording();
            });
            if (journal != null) await journal.Completion;
            folder.Delete(true);
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CaptureUsesActualCriticalThresholdAndRecordsHealing()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var directory = Directory.CreateTempSubdirectory("dl-vitals-");
        EntityUid body = default;
        var trace = server.EntMan.System<ReconstructionSystem>();
        try
        {
            await server.WaitAssertion(() =>
            {
                trace.StartRecording(directory.FullName, Round, () => true);
                var em = server.EntMan;
                trace.Observe(map.GridCoords.EntityId); // The recording starts after the test map was made.
                body = em.SpawnAttachedTo("MobHuman", map.GridCoords);
                trace.Record(TraceKind.Action, actor: body);
                var thresholds = em.System<MobThresholdSystem>();
                thresholds.SetMobStateThreshold(body, 123, MobState.Critical);
                var damage = em.System<DamageableSystem>();
                var component = em.GetComponent<DamageableComponent>(body);
                damage.SetDamage(body, component, new DamageSpecifier { DamageDict = { ["Blunt"] = 10 } });
                damage.SetDamage(body, component, new DamageSpecifier { DamageDict = { ["Blunt"] = 4 } });
                trace.StopRecording();
            });
            var frame = new TraceReader(directory.FullName).Read(
                new TraceRequest(TraceAction.History) { Round = Round, Selected = (int)body });
            Assert.That(frame.Vitals.ContainsKey((int)body), Is.True,
                $"shape={frame.SelectedShape} map={frame.Map} markers={frame.Markers.Length} " +
                string.Join(" / ", frame.Events.Take(20).Select(e => $"{e.Kind} {e.Text}")));
            Assert.That(frame.Vitals[(int)body].Remaining, Is.EqualTo(11900));
            Assert.That(frame.Events.Any(e => e.Kind == TraceKind.Vitals && e.Text.Contains("113/123")), Is.True);
        }
        finally
        {
            await server.WaitPost(() => { if (trace.Journal != null) trace.StopRecording(); });
            directory.Delete(true);
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PlaybackPanAndReadOnlyInventoryUseTheRecordedFrame()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var server = pair.Server;
        var admins = server.ResolveDependency<IAdminManager>();
        var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
        var host = pair.Player!;
        var system = server.EntMan.System<ReconstructionSystem>();
        var folder = Directory.CreateTempSubdirectory("dl-playback-");
        TraceArchive journal = null;
        TraceMap Screen() => Descendants(ui.WindowRoot).OfType<TraceMap>().Single();
        ReconstructionEui Room() => ((HashSet<ReconstructionEui>)typeof(ReconstructionSystem)
            .GetField("_room", Private)!.GetValue(system)!).Single();
        async Task WaitFor(Func<TraceFrame, bool> condition)
        {
            for (var i = 0; i < 80; i++)
            {
                await pair.RunTicksSync(3);
                var done = false;
                await pair.Client.WaitPost(() => done = Descendants(ui.WindowRoot).OfType<TraceMap>()
                    .Any(m => m.Frame is { } f && condition(f)));
                if (done) return;
                await Task.Delay(10);
            }
            Assert.Fail("Timed out waiting for the review frame.");
        }

        try
        {
            await using (var seed = new TraceArchive(folder.FullName, reserveCheck: () => true))
            {
                void Add(TraceFact fact) => Assert.That(seed.TryWrite(Round, fact), Is.True);
                Add(new TraceFact(Start, 1, TraceKind.Spawn, Subject: 7, Map: 1, X: 2, Count: (int)TraceShape.Person, Detail: "Свидетель") { Prototype = "MobHuman" });
                Add(new TraceFact(Start, 1, TraceKind.Spawn, Subject: 8, Map: 1, Count: (int)TraceShape.Item, Detail: "Рюкзак") { Prototype = "ClothingBackpack" });
                Add(new TraceFact(Start, 1, TraceKind.Spawn, Subject: 9, Map: 1, Count: (int)TraceShape.Item, Detail: "Маркер") { Prototype = "Pen" });
                Add(new TraceFact(Start, 1, TraceKind.Spawn, Subject: 10, Map: 1, Count: (int)TraceShape.Item,
                    Detail: "Скафандр") { Prototype = "ClothingOuterHardsuitM86" });
                Add(new(Start, 1, TraceKind.Insert, Subject: 10, Target: 7, Detail: "outerClothing"));
                Add(new(Start, 1, TraceKind.Insert, Subject: 8, Target: 7, Detail: "back"));
                Add(new(Start, 1, TraceKind.Insert, Subject: 9, Target: 7, Detail: "body_part_slot_left hand"));
                Add(new(Start, 1, TraceKind.Checkpoint));
                Add(new(Start + 1000, 2, TraceKind.Move, Subject: 7, Map: 1, X: 5));
                Add(new(Start + 1100, 3, TraceKind.Chat, Actor: 7, Map: 1, X: 5, Detail: "Речь · Свидетель · Проверка"));
                Add(TraceFact.Health(Start + 1199, 3, 7, new TraceVitals(0, 12000, Content.Shared.Mobs.MobState.Alive)));
                Add(new(Start + 1200, 3, TraceKind.Shot, Actor: 17, Subject: 18, Map: 1, X: 4, Link: 24));
                Add(new(Start + 1210, 4, TraceKind.Damage, Actor: 17, Subject: 19, Target: 7, Source: 18, Map: 1, X: 5, Value: 7, Link: 24));
                Add(TraceFact.Health(Start + 1210, 4, 7, new TraceVitals(700, 12000, Content.Shared.Mobs.MobState.Alive)));
                Add(new(Start + 1300, 3, TraceKind.Pickup, Actor: 7, Subject: 9, Map: 1, X: 5));
                Add(new(Start + 1400, 3, TraceKind.Insert, Subject: 9, Target: 8, Detail: "bag"));
                Add(new(Start + 2000, 4, TraceKind.Move, Subject: 7, Map: 1, X: 8));
            }
            await server.WaitAssertion(() =>
            {
                Assert.That(system.Journal, Is.Null);
                system.StartRecording(folder.FullName, 0, () => true);
                journal = system.Journal!;
                admins.PromoteHost(host);
                Assert.That(system.Open(host, Round), Is.True);
            });
            await WaitFor(f => f.At == Start + 2000);
            await pair.Client.WaitPost(() => Press(ui.WindowRoot, "Найти"));
            await WaitFor(f => f.Action == TraceAction.Search && f.Playing);
            await pair.Client.WaitPost(() => Press(Descendants(ui.WindowRoot).OfType<Button>()
                .Single(b => b.Text?.EndsWith("Объект Свидетель") == true)));
            await WaitFor(f => f.Selected == 7 && f.At == Start + 2000);
            await pair.Client.WaitAssertion(() =>
            {
                var frame = Screen().Frame!;
                Assert.That(frame.Playing, Is.True);
                Assert.That(frame.X, Is.EqualTo(8));
                Assert.That(frame.Prototypes[9], Is.EqualTo("Pen"));
                Assert.That(frame.Prototypes[10], Is.EqualTo("ClothingOuterHardsuitM86"));
                var suit = Descendants(ui.WindowRoot).OfType<BaseButton>().Single(b => b.Name == "ReviewSlot_outerClothing");
                var art = suit.GetType().GetField("_icon", Private)!.GetValue(suit)!;
                Assert.That(art.GetType().GetField("_layers", Private)!.GetValue(art), Is.Not.Empty);
                Assert.That(typeof(TraceMap).GetField("_bubbles", Private)!.GetValue(Screen()), Has.Count.EqualTo(1));
                Assert.That(typeof(TraceMap).GetField("_items", Private)!.GetValue(Screen()), Has.Count.EqualTo(1));
                var bag = Descendants(ui.WindowRoot).OfType<BaseButton>().Single(b => b.Name == "ReviewSlot_back");
                Assert.That(bag.ToolTip, Does.Contain("Рюкзак"));
                Assert.That(bag.SetWidth, Is.EqualTo(48));
                Press(bag);
                var icon = Descendants(ui.WindowRoot).OfType<BaseButton>().Single(b => b.Name == "ReviewItem_9");
                Assert.That(icon.Parent, Is.TypeOf<GridContainer>());
                Assert.That(icon.ToolTip, Is.EqualTo("Маркер #9"));
                Assert.That(icon.SetWidth, Is.EqualTo(bag.SetWidth));
                Assert.That(Descendants(ui.WindowRoot).OfType<Button>().Any(b => b.Text == "Маркер #9"), Is.False);
                Assert.That(Screen().Frame!.Selected, Is.EqualTo(7));
                Press(ui.WindowRoot, "−1");
            });
            await WaitFor(f => f.At == Start + 1000 && f.Selected == 7);
            await pair.Client.WaitAssertion(() =>
            {
                var hand = Descendants(ui.WindowRoot).OfType<BaseButton>().Single(b => b.Name == "ReviewSlot_left hand");
                Assert.That(hand.ToolTip, Does.Contain("Маркер"));
                Assert.That(Descendants(ui.WindowRoot).OfType<Label>().Any(l => l.Text == "Нет вложений"), Is.True);
                Press(ui.WindowRoot, "К концу");
            });
            await WaitFor(f => f.At == Start + 2000 && f.Selected == 7);
            await pair.Client.WaitAssertion(() =>
            {
                Press(Descendants(ui.WindowRoot).OfType<BaseButton>().Single(b => b.Name == "ReviewItem_9"));
                Press(ui.WindowRoot, "Следить");
            });
            await WaitFor(f => f.Selected == 9 && f.Focus == 7 && f.Playing);
            await pair.Client.WaitPost(() => Press(ui.WindowRoot, "−1"));
            await WaitFor(f => f.At == Start + 1000 && f.X == 5 && f.Playing);
            TraceMap map = null;
            await pair.Client.WaitPost(() =>
            {
                map = Screen();
                var size = new Vector2(700, 450);
                map.Measure(size);
                map.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
            });
            var start = new Vector2(350, 220);
            var end = new Vector2(200, 220);
            await pair.Client.DoGuiEvent(map, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                BoundKeyState.Down, default, false, start, start));
            await pair.Client.WaitPost(() => typeof(TraceMap).GetMethod("MouseMove", Private)!.Invoke(map,
                new object[] { new GUIMouseMoveEventArgs(end - start, map, end, default, end, end) }));
            await WaitFor(f => f.Inspecting && !f.Playing && f.X == 5);
            await pair.Client.DoGuiEvent(map, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                BoundKeyState.Up, default, false, end, end));
            await WaitFor(f => f.Inspecting && !f.Playing && f.X > 10);
            await pair.Client.WaitPost(() => Press(ui.WindowRoot, "К объекту"));
            await WaitFor(f => f.Playing && !f.Inspecting && f.X == 5);
            await server.WaitPost(() => typeof(ReconstructionSystem).GetField("_playAt", Private)!.SetValue(system, TimeSpan.Zero));
            await WaitFor(f => f.At == Start + 2000 && f.X == 8);
            await pair.Client.WaitPost(() => Press(ui.WindowRoot, "Ⅱ"));
            await WaitFor(f => f.Paused && !f.Playing);
            await pair.Client.WaitPost(() => Press(ui.WindowRoot, "−1"));
            await WaitFor(f => f.At == Start + 1000 && f.Paused);
            await pair.Client.WaitPost(() => Press(ui.WindowRoot, "К концу"));
            await WaitFor(f => f.At == Start + 2000 && !f.Playing);
            await pair.Client.WaitAssertion(() =>
            {
                var history = Screen().Frame!;
                Assert.That(history.Vitals[7].Remaining, Is.EqualTo(11300));
                Assert.That(history.Damage.Single().Value, Is.EqualTo(7));
                Press(ui.WindowRoot, "Бой · 1");
                var hit = Descendants(ui.WindowRoot).OfType<Button>().Single(b => b.Text?.Contains("→ Свидетель") == true);
                Press(hit);
            });
            await WaitFor(f => f.Selected == 7 && f.At == Start + 1210 && f.Paused);
            await pair.Client.WaitPost(() => Press(ui.WindowRoot, "Назад"));
            await WaitFor(f => f.At == Start + 2000 && f.Paused);
            await server.WaitPost(() => Room().Close());
            await pair.RunTicksSync(8);
        }
        finally
        {
            if (journal != null)
            {
                await server.WaitPost(() => system.StopRecording());
                await journal.Completion;
            }
            folder.Delete(true);
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OneClientAndTenSpectatorsShareRoundAndControl()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var server = pair.Server;
        var admins = server.ResolveDependency<IAdminManager>();
        var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
        var host = pair.Player!;
        var viewers = await server.AddDummySessions(10);
        await PoolManager.WaitUntil(server, () => viewers.All(p => p.Status == SessionStatus.InGame));

        var folder = Directory.CreateTempSubdirectory("dl-review-");
        ReconstructionSystem system = null!;
        TraceArchive journal = null!;
        T Field<T>(string name) => (T) typeof(ReconstructionSystem).GetField(name, Private)!.GetValue(system)!;
        HashSet<ReconstructionEui> Room() => Field<HashSet<ReconstructionEui>>("_room");
        static TraceFrame State(ReconstructionEui eui) => (TraceFrame) eui.GetNewState();
        TraceFrame Screen() => Descendants(ui.WindowRoot).OfType<TraceMap>().Single().Frame!;
        try
        {
            // Complete the test round before opening the reader. Never attach to a configured archive.
            await using (var seed = new TraceArchive(folder.FullName, reserveCheck: () => true))
            {
                void Add(TraceFact fact) => Assert.That(seed.TryWrite(Round, fact), Is.True);
                Add(new(Start, 1, TraceKind.Spawn, Subject: 7, Map: 1, Count: (int) TraceShape.Person, Detail: "Свидетель"));
                // The default camera follows attached players, not unoccupied bodies.
                Add(new(Start, 1, TraceKind.Attach, Subject: 7, User: host.UserId.UserId, Detail: host.Name));
                Add(new(Start, 1, TraceKind.Checkpoint));
                Add(new(Start + 1000, 2, TraceKind.Chat, Actor: 7, Map: 1, Detail: "Первое сообщение"));
                Add(new(Start + 2000, 3, TraceKind.Chat, Actor: 7, Map: 1, Detail: "Второе сообщение"));
            }

            await server.WaitAssertion(() =>
            {
                system = server.EntMan.System<ReconstructionSystem>();
                Assert.That(system.Journal, Is.Null);
                system.StartRecording(folder.FullName, 0, () => true);
                journal = system.Journal!;
                admins.PromoteHost(host);
                var data = admins.GetAdminData(host)!;
                var flags = data.Flags;
                data.Flags = AdminFlags.Logs;
                Assert.That(system.Open(host, Round), Is.False);
                data.Flags = AdminFlags.Reconstruction;
                Assert.That(system.Open(host, Round), Is.False);
                data.Flags = flags;
                Assert.That(system.Open(host, Round), Is.True);
                Assert.That(system.Open(host, Round), Is.False);
            });
            await PoolManager.WaitUntil(server, () => Field<TraceFrame>("_frame").At == Start + 2000);
            await pair.RunTicksSync(8);
            await pair.Client.WaitAssertion(() =>
            {
                var frame = Screen();
                Assert.That(frame, Is.SameAs(Descendants(ui.WindowRoot).OfType<TraceTimeline>().Single().Frame));
                Assert.That(frame.Round, Is.EqualTo(Round));
                Assert.That(frame.CanDrive, Is.True);
                Assert.That(frame.Map, Is.EqualTo(1));
                Assert.That(frame.Markers.Select(m => m.Id), Is.EquivalentTo(new[] { 7 }));
                Assert.That(frame.Events.Count(e => e.Kind == TraceKind.Chat), Is.EqualTo(2));
                // Use the real client's button handler and network path to seek backwards.
                Press(ui.WindowRoot, "−1");
            });
            await pair.RunTicksSync(8);
            await PoolManager.WaitUntil(server, () => Field<TraceFrame>("_frame").At == Start + 1000);
            await server.WaitAssertion(() =>
            {
                var primary = Room().Single();
                var reader = Field<TraceReader>("_reader");
                Assert.That(reader, Is.Not.Null);
                var frame = State(primary);
                Assert.That(frame.Events.Count(e => e.Kind == TraceKind.Chat), Is.EqualTo(1));
                foreach (var viewer in viewers)
                {
                    admins.PromoteHost(viewer);
                    Assert.That(system.Open(viewer, Round + 1), Is.True);
                }
                Assert.That(Room(), Has.Count.EqualTo(11));
                foreach (var spectator in Room().Where(v => v != primary))
                {
                    var copy = State(spectator);
                    Assert.That(copy.CanDrive, Is.False);
                    Assert.That(copy.Round, Is.EqualTo(Round));
                    Assert.That(copy.At, Is.EqualTo(frame.At));
                    Assert.That(copy.Events, Is.SameAs(frame.Events));
                    Assert.That(copy.Markers, Is.SameAs(frame.Markers));
                    spectator.HandleMessage(new TraceRequest(TraceAction.Take));
                    spectator.HandleMessage(new TraceRequest(TraceAction.Seek) { Round = Round + 1 });
                }
                Assert.That(Field<TraceReader>("_reader"), Is.SameAs(reader));
                Assert.That(Field<TraceRequest>("_pending"), Is.Null);
                Assert.That(State(primary).CanDrive, Is.True);
                primary.HandleMessage(new TraceRequest(TraceAction.Pass) { Query = viewers[0].Name });
                Assert.That(State(primary).CanDrive, Is.False);
                Assert.That(State(Room().Single(v => v.Player == viewers[0])).CanDrive, Is.True);
            });
            await pair.RunTicksSync(8);
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(Screen().CanDrive, Is.False);
                Assert.That(Screen().Leader, Is.EqualTo(viewers[0].Name));
                Assert.That(Descendants(ui.WindowRoot).OfType<Button>().Single(b => b.Text == "−1").Disabled, Is.True);
            });
            await server.WaitAssertion(() =>
            {
                var former = Room().Single(v => v.Player == viewers[0]);
                admins.DeAdmin(viewers[0]);
                Assert.That(former.IsShutDown, Is.True);
                Assert.That(Room(), Has.Count.EqualTo(10));
                Assert.That(system.Open(viewers[0], Round), Is.False);
                Assert.That(State(former).Events, Is.Empty);
            });
            await pair.RunTicksSync(8);
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(Screen().Leader, Is.Empty);
                Press(ui.WindowRoot, "Управлять");
            });
            await pair.RunTicksSync(8);
            await pair.Client.WaitAssertion(() => Assert.That(Screen().CanDrive, Is.True));
            await server.WaitAssertion(() =>
            {
                admins.DeAdmin(host);
                Assert.That(system.Open(host, Round), Is.False);
                foreach (var v in Room().ToArray())
                    v.Close();
                Assert.That(Room(), Is.Empty);
                Assert.That(Field<TraceReader>("_reader"), Is.Null);
            });
            await pair.RunTicksSync(8);
            await pair.Client.WaitAssertion(() => Assert.That(Descendants(ui.WindowRoot).OfType<TraceMap>(), Is.Empty));
        }
        finally
        {
            if (journal != null)
            {
                await server.WaitPost(() => system.StopRecording());
                await journal.Completion;
            }
            await server.RemoveAllDummySessions();
            folder.Delete(true);
        }
        await pair.CleanReturnAsync();
    }

    private static void Press(Control root, string caption)
    {
        var button = Descendants(root).OfType<Button>().Single(b => b.Text == caption);
        Press(button);
    }

    private static void Press(BaseButton button)
    {
        Assert.That(button.Disabled, Is.False);
        var pressed = (Action<BaseButton.ButtonEventArgs>) typeof(BaseButton).GetField("OnPressed", Private)!.GetValue(button)!;
        pressed(new BaseButton.ButtonEventArgs(button, null!));
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var item in Descendants(child))
                yield return item;
        }
    }
}
