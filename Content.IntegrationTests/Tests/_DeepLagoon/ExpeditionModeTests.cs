using System;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Content.Client.Salvage.UI;
using Content.Client._DeepLagoon.Voyages;
using Content.Server.Salvage.Expeditions;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Server._DeepLagoon.Economy;
using Content.Server._DeepLagoon.Voyages;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Expeditions;
using Content.Shared._DeepLagoon.Voyages;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ExpeditionModeTests
{
    [Test]
    public async Task HotEnableKeepsClassicReturnAndSwitchesFreeConsoles()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var ent = server.EntMan;
        var voyages = ent.System<VoyageSystem>();
        var map = await pair.CreateTestMap();
        var ui = ent.System<SharedUserInterfaceSystem>();
        var key = SalvageConsoleUiKey.Expedition;
        SalvageExpeditionConsoleState State(EntityUid console)
        {
            Assert.That(ui.TryGetUiState<SalvageExpeditionConsoleState>(console, key, out var state), Is.True);
            return state!;
        }

        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SectorEconomyCVars.Enabled, false);
            server.CfgMan.SetCVar(SectorExpeditionCVars.Enabled, false);
            var maps = ent.System<SharedMapSystem>();
            var tile = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            maps.SetTile(map.Grid, Vector2i.Zero, tile);
            ent.EnsureComponent<ShuttleComponent>(map.Grid);
            var data = ent.EnsureComponent<SalvageExpeditionDataComponent>(map.Grid);
            var console = ent.SpawnAttachedTo("ComputerSalvageExpedition", new EntityCoordinates(map.Grid, .5f, .5f));
            var disk = ent.SpawnAttachedTo("ComputerTabletopUndergroundExpeditions", new EntityCoordinates(map.Grid, .5f, .5f));
            Assert.That(State(console).SectorMode, Is.False);
            server.CfgMan.SetCVar(SectorExpeditionCVars.Enabled, true);
            Assert.That(State(console).SectorMode, Is.True);
            Assert.That(State(disk).SectorMode, Is.False);
            server.CfgMan.SetCVar(SectorExpeditionCVars.Enabled, false);
            Assert.That(State(console).SectorMode, Is.False);

            // An accepted classic mission owns the console even before a planet is ready.
            data.Enabled = true;
            data.ActiveMission = 1;
            data.Missions[1] = new SalvageMissionParams { Index = 1, MissionType = SalvageMissionType.Elimination };
            server.CfgMan.SetCVar(SectorExpeditionCVars.Enabled, true);
            Assert.That(State(console).SectorMode, Is.False);
            var mission = ent.AddComponent<SalvageExpeditionComponent>(map.MapUid);
            mission.Station = map.Grid.Owner;
            mission.MissionParams = data.Missions[1];
            mission.Stage = ExpeditionStage.Running;
            var home = maps.CreateMap(out _);
            var origin = new EntityCoordinates(home, Vector2.Zero);
            mission.ReturnLocations[map.Grid.Owner] = (origin, Angle.Zero);
            data.CanFinish = true;
            ent.EventBus.RaiseLocalEvent(console, new FinishSalvageMessage());
            Assert.That(mission.Stage, Is.EqualTo(ExpeditionStage.FinalCountdown));
            Assert.That(State(console).SectorMode, Is.False);
            var jump = new FTLStartedEvent(map.Grid.Owner, origin, map.MapUid, Matrix3x2.Identity, Angle.Zero);
            ent.EventBus.RaiseLocalEvent(map.Grid.Owner, ref jump, true);
            ent.RemoveComponent<SalvageExpeditionComponent>(map.MapUid);
            Assert.That(data.Claimed, Is.False);
            Assert.That(State(console).SectorMode, Is.False, "Map retirement can precede arrival.");
            ent.System<SharedTransformSystem>().SetCoordinates(map.Grid.Owner, origin);
            var arrived = new FTLCompletedEvent(map.Grid.Owner, home);
            ent.EventBus.RaiseLocalEvent(map.Grid.Owner, ref arrived, true);
            Assert.That(State(console).SectorMode, Is.True);
        });

        await PoolManager.WaitUntil(server, () => voyages.Ready);
        await server.WaitAssertion(() =>
        {
            var cycle = voyages.WorldSnapshot.Cycle;
            Assert.That(cycle, Is.Not.EqualTo(Guid.Empty));
            server.CfgMan.SetCVar(SectorExpeditionCVars.Enabled, false);
            server.CfgMan.SetCVar(SectorExpeditionCVars.Enabled, true);
            Assert.That(voyages.Ready, Is.True);
            Assert.That(voyages.WorldSnapshot.Cycle, Is.EqualTo(cycle));
            Assert.That(server.CfgMan.GetCVar(SectorEconomyCVars.Enabled), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OpenConsoleChangesViewInPlaceInBothDirections()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var ent = pair.Client.EntMan;
            var owner = ent.Spawn(null, MapCoordinates.Nullspace);
            using var bui = new SalvageExpeditionConsoleBoundUserInterface(owner, SalvageConsoleUiKey.Expedition);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var sectors = ent.System<SectorExpeditionUiSystem>();
            typeof(BoundUserInterface).GetMethod("Open", flags)!.Invoke(bui, null);
            void Show(bool sector)
            {
                var state = new SalvageExpeditionConsoleState(TimeSpan.Zero, false, false, false, 0, [])
                    { SectorMode = sector };
                bui.GetType().GetMethod("UpdateState", flags)!.Invoke(bui, [state]);
                Assert.That(bui.IsOpened, Is.True);
                Assert.That(sectors.Window?.IsOpen == true, Is.EqualTo(sector));
                var classic = bui.GetType().GetField("_window", flags)!.GetValue(bui) as SalvageExpeditionWindow;
                Assert.That(classic?.IsOpen == true, Is.EqualTo(!sector));
            }

            Show(false);
            Show(true);
            var open = sectors.Window;
            Show(true);
            Assert.That(sectors.Window, Is.SameAs(open));
            Show(false);
            Show(true);
            Show(false);
        });
        await pair.CleanReturnAsync();
    }
}
