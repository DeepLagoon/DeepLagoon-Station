#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Client.Verbs;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Systems;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

/// <summary>
/// A connected ordinary character uses the normal harvest/pickup/input and
/// networked context-menu paths. Mature plants, power and paid prerequisite
/// research are test fixtures; the botanical archive is never injected or
/// modified directly.
/// </summary>
[TestFixture]
public sealed class BotanicalResearchPlayerTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private const string ProjectId = "DLHydroponicsSpecimens";
    private const string TechId = "Hydroponics";
    private const int FundingCost = 5500;
    private static readonly Vector2 Garden = new(0.5f, 0.5f);
    private static readonly Vector2 Lab = new(5.5f, 0.5f);

    [Test]
    public async Task RealHarvestAndNetworkedFundingRejectUnpoweredDuplicateAccessAndStaleServer()
    {
        await Server.WaitPost(() =>
        {
            for (var x = 0; x < 8; x++)
            for (var y = 0; y < 3; y++)
                MapMan.SetTile(MapData.Grid, new Vector2i(x, y), new Tile(TileMan[Plating].TileId));
            SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner);
            Transform.SetCoordinates(SPlayer, At(Garden));
        });
        await RunTicks(5);

        var peppers = await HarvestReady("ChillyPlants", new Vector2(1.5f, 0.5f));
        var tomatoes = await HarvestReady("BlueTomatoPlants", new Vector2(0.5f, 1.5f));

        NetEntity a = default, b = default, console = default;
        await Server.WaitPost(() =>
        {
            a = SEntMan.GetNetEntity(SEntMan.SpawnEntity("ResearchAndDevelopmentServer", At(new Vector2(6.5f, 0.5f))));
            b = SEntMan.GetNetEntity(SEntMan.SpawnEntity("ResearchAndDevelopmentServer", At(new Vector2(5.5f, 1.5f))));
            console = SEntMan.GetNetEntity(SEntMan.SpawnEntity("ComputerResearchAndDevelopment", At(new Vector2(4.5f, 0.5f))));
            var research = SEntMan.System<ResearchSystem>();
            foreach (var server in new[] { a, b })
            {
                var uid = ToServer(server);
                // Ordinary prerequisites and exact payment budget, not free tech unlock.
                research.AddTechnology(uid, "BasicParts");
                research.ModifyServerPoints(uid, FundingCost);
                SetPower(uid, true);
            }

            // Same configured name on purpose: a server's display name alone
            // cannot be used to distinguish two fully eligible projects.
            SEntMan.GetComponent<ResearchServerComponent>(ToServer(a)).ServerName = "Specimen lab";
            SEntMan.GetComponent<ResearchServerComponent>(ToServer(b)).ServerName = "Specimen lab";
            SetPower(ToServer(a), false);
            SetPower(ToServer(console), true);
            research.RegisterClient(ToServer(console), ToServer(a));

            // Stock Lagoon consoles are open access; use the normal configurable
            // reader to exercise an owner who locked their own laboratory.
            var reader = SEntMan.GetComponent<AccessReaderComponent>(ToServer(console));
            SEntMan.System<AccessReaderSystem>().SetAccesses(ToServer(console), reader, ["Maintenance"]);
        });
        // PowerNetSystem publishes receiver state on its 0.5-second simulation
        // interval, not every tick. Advance game time even at a high tickrate.
        await RunSeconds(1);

        await AssertPower(a, false);
        await AssertPower(b, true);
        await AssertPower(console, true);

        // A genuine crop must be held, and the click must actually be in range.
        await PickByClient(peppers[0]);
        await Click(a); // Still in the garden, six tiles from this server.
        await AssertHeld(peppers[0]);
        await AssertState(a, 0, FundingCost, false);
        await MovePlayer(Lab);
        await Click(a); // In range but there is no power.
        await AssertHeld(peppers[0]);
        await AssertState(a, 0, FundingCost, false);

        await ChangePower(a, true);
        await Click(a);
        await AssertConsumed(peppers[0]);
        await AssertState(a, 1, FundingCost, false);
        await AssertState(b, 0, FundingCost, false);

        // Two separate real fruit of exactly the same lineage: no second
        // credit at A; a physically different server can receive its own sample.
        await MovePlayer(Garden);
        await PickByClient(peppers[1]);
        await MovePlayer(Lab);
        await Click(a);
        await AssertHeld(peppers[1]);
        await AssertState(a, 1, FundingCost, false);
        await Click(b);
        await AssertConsumed(peppers[1]);
        await AssertState(b, 1, FundingCost, false);

        await MovePlayer(Garden);
        await PickByClient(tomatoes[0]);
        await MovePlayer(Lab);
        await Click(a);
        await AssertConsumed(tomatoes[0]);
        await AssertState(a, 2, FundingCost, false);

        await MovePlayer(Garden);
        await PickByClient(tomatoes[1]);
        await MovePlayer(Lab);
        await Click(b);
        await AssertConsumed(tomatoes[1]);
        await AssertState(b, 2, FundingCost, false);

        // Even with the archive complete, a protected console must not present
        // an executable funding choice to a character without the keycard.
        Assert.That(await RequestFundingVerb(console, a), Is.Null);
        await PlaceInHands("ResearchIDCard");
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<AccessReaderSystem>().IsAllowed(SPlayer, ToServer(console)), Is.True);
        });

        await ChangePower(console, false);
        Assert.That(await RequestFundingVerb(console, a), Is.Null);
        await ChangePower(console, true);

        // This is the serialized verb received from the real server, not a local
        // delegate reconstructed for a test. Old clients can hold this menu
        // entry while their console changes the selected research server.
        var old = await RequestFundingVerb(console, a);
        Assert.That(old, Is.Not.Null);

        // A previously visible verb is revalidated at execution time.
        await ChangePower(console, false);
        await ExecuteFundingVerb(console, old!);
        await AssertState(a, 2, FundingCost, false);
        await ChangePower(console, true);
        await Drop(); // Lose console access after opening its context menu.
        await ExecuteFundingVerb(console, old!);
        await AssertState(a, 2, FundingCost, false);

        await PlaceInHands("ResearchIDCard");
        old = await RequestFundingVerb(console, a);
        Assert.That(old, Is.Not.Null);
        await Server.WaitPost(() => SEntMan.System<ResearchSystem>().RegisterClient(ToServer(console), ToServer(b)));
        await RunTicks(5);

        await ExecuteFundingVerb(console, old!);
        await AssertState(a, 2, FundingCost, false);
        await AssertState(b, 2, FundingCost, false); // Stale A must NOT buy on B.

        // A fresh context entry at B legitimately purchases on B only. Replay
        // cannot debit the same database again, and A's evidence is unchanged.
        var fresh = await RequestFundingVerb(console, b);
        Assert.That(fresh, Is.Not.Null);
        Assert.That(old!.CompareTo(fresh), Is.Not.Zero);
        await ExecuteFundingVerb(console, fresh!);
        await AssertState(a, 2, FundingCost, false);
        await AssertState(b, 2, 0, true);
        await ExecuteFundingVerb(console, fresh!);
        await AssertState(b, 2, 0, true);
        Assert.That(await RequestFundingVerb(console, b), Is.Null);
        await Server.WaitAssertion(() =>
        {
            var database = SEntMan.GetComponent<TechnologyDatabaseComponent>(ToServer(console));
            Assert.That(database.UnlockedRecipes.Any(recipe => recipe.Id == "PlantSelector"), Is.True);
            Assert.That(SEntMan.GetComponent<BotanicalResearchArchiveComponent>(ToServer(b)).CompletedProjects.Contains(ProjectId), Is.True);
        });
    }

    private EntityCoordinates At(Vector2 tile) => new(MapData.Grid.Owner, tile);

    private async Task MovePlayer(Vector2 position)
    {
        await Server.WaitPost(() => Transform.SetCoordinates(SPlayer, At(position)));
        await RunTicks(5);
    }

    private void SetPower(EntityUid machine, bool powered)
    {
        var power = SEntMan.System<PowerReceiverSystem>();
        // Bypass the external supply only in the powered fixture. Disabling
        // the device itself also shuts down its real internal UPS battery;
        // merely cutting external supply leaves R&D consoles operational.
        power.SetNeedsPower(machine, !powered);
        power.SetPowerDisabled(machine, !powered);
    }

    private async Task ChangePower(NetEntity machine, bool powered)
    {
        await Server.WaitPost(() => SetPower(ToServer(machine), powered));
        await RunSeconds(1);
        await AssertPower(machine, powered);
    }

    private async Task AssertPower(NetEntity machine, bool powered)
    {
        await Server.WaitAssertion(() =>
        {
            var receiver = SEntMan.GetComponent<ApcPowerReceiverComponent>(ToServer(machine));
            Assert.That(receiver.NeedsPower, Is.EqualTo(!powered));
            Assert.That(receiver.PowerDisabled, Is.EqualTo(!powered));
            Assert.That(SEntMan.System<PowerNetSystem>().IsPoweredCalculate(receiver), Is.EqualTo(powered));
            Assert.That(receiver.Powered, Is.EqualTo(powered),
                $"PowerNetSystem must publish the settled device state. Machine {machine}, " +
                $"tick period {TickPeriod}s, recalculate {receiver.Recalculate}, received {receiver.PowerReceived}.");
        });
    }

    private async Task<NetEntity[]> HarvestReady(string species, Vector2 position)
    {
        NetEntity plant = default;
        await Server.WaitPost(() =>
        {
            var tray = SEntMan.SpawnEntity("hydroponicsTray", At(position));
            var uid = SEntMan.SpawnEntity(species, At(position));
            SEntMan.System<PlantTraySystem>().PlantingPlantInTray(tray, uid);
            var holder = SEntMan.GetComponent<PlantHolderComponent>(uid);
            // Fast-forward only the fixture's growth clock, not the harvest.
            holder.Age = 20;
            holder.ReadyForHarvest = true;
            holder.NextUpdate = TimeSpan.MaxValue;
            holder.YieldMod = 1;
            SEntMan.Dirty(uid, holder);
            plant = SEntMan.GetNetEntity(uid);
        });
        await RunTicks(5);
        await Click(plant);
        NetEntity[] products = [];
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<PlantHolderComponent>(ToServer(plant)).ReadyForHarvest, Is.False);
            var grown = SEntMan.EntityQuery<ProduceComponent>()
                .Where(produce => produce.PlantProtoId?.Id == species).ToArray();
            Assert.That(grown, Has.Length.EqualTo(2), $"Harvest of {species} didn't produce two specimens via client input.");
            foreach (var crop in grown)
            {
                Assert.That(SEntMan.HasComponent<GrownHarvestProductComponent>(crop.Owner), Is.True);
                Assert.That(crop.PlantData, Is.Not.Null);
            }
            products = grown.Select(crop => SEntMan.GetNetEntity(crop.Owner)).ToArray();
        });
        return products;
    }

    private async Task Click(NetEntity target)
    {
        NetCoordinates coords = default;
        await Server.WaitAssertion(() =>
            coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(ToServer(target)).Coordinates));
        // Real client input command, not direct InteractUsingEvent or system call.
        await PressKey(EngineKeyFunctions.Use, coordinates: coords, cursorEntity: target);
        await RunTicks(5);
    }

    private async Task PickByClient(NetEntity fruit)
    {
        await Click(fruit);
        await AssertHeld(fruit);
    }

    private async Task AssertHeld(NetEntity fruit)
    {
        await Server.WaitAssertion(() => Assert.That(Hands.ActiveHandEntity, Is.EqualTo(ToServer(fruit))));
        await Client.WaitAssertion(() =>
        {
            var held = CEntMan.GetComponent<HandsComponent>(CPlayer).ActiveHandEntity;
            Assert.That(held, Is.Not.Null);
            Assert.That(CEntMan.GetNetEntity(held!.Value), Is.EqualTo(fruit));
        });
    }

    private async Task AssertConsumed(NetEntity fruit)
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(Hands.ActiveHandEntity, Is.Null);
            Assert.That(SEntMan.TryGetEntity(fruit, out var item) &&
                        item != null && SEntMan.EntityExists(item.Value), Is.False);
        });
        await Client.WaitAssertion(() =>
            Assert.That(CEntMan.GetComponent<HandsComponent>(CPlayer).ActiveHandEntity, Is.Null));
    }

    private async Task AssertState(NetEntity server, int count, int points, bool unlocked)
    {
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(server);
            var submitted = SEntMan.TryGetComponent<BotanicalResearchArchiveComponent>(uid, out var archive) &&
                            archive.Submitted.TryGetValue(ProjectId, out var crops)
                ? crops.Count : 0;
            Assert.That(submitted, Is.EqualTo(count));
            Assert.That(SEntMan.GetComponent<ResearchServerComponent>(uid).Points, Is.EqualTo(points));
            Assert.That(SEntMan.System<ResearchSystem>().IsTechnologyUnlocked(uid, TechId), Is.EqualTo(unlocked));
        });
    }

    private async Task<Verb?> RequestFundingVerb(NetEntity console, NetEntity linkedServer)
    {
        // The text is constructed in the server's locale just like the normal
        // menu. Extra parameters also permit testing an old verb's identity
        // before the server-binding fix.
        string expected = string.Empty;
        await Server.WaitPost(() =>
        {
            var tech = ProtoMan.Index<TechnologyPrototype>(TechId);
            var server = SEntMan.GetComponent<ResearchServerComponent>(ToServer(linkedServer));
            expected = Loc.GetString("dl-bio-project-complete-verb",
                ("name", Loc.GetString(tech.Name)), ("cost", FundingCost),
                ("server", server.ServerName), ("serverId", server.Id));
        });
        var verbs = Client.System<VerbSystem>();
        VerbsResponseEvent? message = null;
        void OnResponse(VerbsResponseEvent reply)
        {
            if (reply.Entity == console)
                message = reply;
        }
        try
        {
            await Client.WaitPost(() =>
            {
                verbs.OnVerbsResponse += OnResponse;
                verbs.GetVerbs(console, CPlayer, [typeof(InteractionVerb)], out _, false);
            });
            for (var i = 0; i < 15 && message == null; i++)
                await RunTicks(5);
            Assert.That(message, Is.Not.Null, "No server response to a real client context verb request.");
            return message!.Verbs?.OfType<InteractionVerb>().SingleOrDefault(verb => verb.Text == expected);
        }
        finally
        {
            await Client.WaitPost(() => verbs.OnVerbsResponse -= OnResponse);
        }
    }

    private async Task ExecuteFundingVerb(NetEntity console, Verb verb)
    {
        // Passing the actual serialized response back uses ExecuteVerbEvent;
        // the server must regenerate and match a currently valid verb itself.
        await Client.WaitPost(() => Client.System<VerbSystem>().ExecuteVerb(console, verb));
        await RunTicks(10);
    }
}
