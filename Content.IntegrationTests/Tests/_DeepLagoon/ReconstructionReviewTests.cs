using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Content.Server._DeepLagoon.Reconstruction;
using Content.Server.Administration.Managers;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Administration;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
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
