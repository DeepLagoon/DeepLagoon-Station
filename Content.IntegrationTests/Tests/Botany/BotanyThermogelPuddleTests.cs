using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Fluids.EntitySystems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids;
using Content.Shared.Fluids.Components;
using Content.Shared.Verbs;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BotanyThermogelPuddleTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";
    private const string Gel = "DLBotanicalThermogel";

    [Test]
    public async Task HeldBeakerSpillOnFreshFloorRetainsGelAndVisiblePuddle()
    {
        var floor = new EntityCoordinates(MapData.Grid.Owner, new Vector2(1.5f, 1.5f));
        await Server.WaitPost(() =>
        {
            for (var x = 0; x < 3; x++)
            for (var y = 0; y < 3; y++)
                MapMan.SetTile(MapData.Grid, new Vector2i(x, y), new Tile(TileMan[Plating].TileId));
            SEntMan.System<AtmosphereSystem>().SetSafeGridAtmosphere(MapData.Grid.Owner);
            Transform.SetCoordinates(SPlayer, floor);
        });
        await RunTicks(5);
        var beaker = await PlaceInHands("Beaker");
        var solutions = SEntMan.System<SharedSolutionContainerSystem>();
        var puddles = SEntMan.System<PuddleSystem>();
        await Server.WaitPost(() =>
        {
            Assert.That(solutions.TryGetDrainableSolution(ToServer(beaker), out var held, out _), Is.True);
            Assert.That(solutions.TryAddReagent(held!.Value, Gel, 10), Is.True);
        });
        await RunTicks(5);
        NetEntity netPuddle = default;
        Color expectedColor = default;
        await Server.WaitAssertion(() =>
        {
            var uid = ToServer(beaker);
            Assert.That(Hands.ActiveHandEntity, Is.EqualTo(uid));
            var tile = MapMan.GetTileRef(MapData.Grid, MapData.Grid.Comp, floor);
            Assert.That(tile.Tile.IsEmpty, Is.False);
            Assert.That(puddles.TryGetPuddle(tile, out _), Is.False, "A new spill needs a fresh tile, not old residue.");
            var actualVerb = SEntMan.System<SharedVerbSystem>().GetLocalVerbs(uid, SPlayer, typeof(Verb))
                .Single(v => v.Text == Loc.GetString("spill-target-verb-get-data-text"));
            actualVerb.Act!();
            Assert.That(solutions.TryGetDrainableSolution(uid, out _, out var emptied), Is.True);
            Assert.That(emptied!.Volume, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(puddles.TryGetPuddle(tile, out var puddle), Is.True, "The real spill verb must create a puddle.");
            netPuddle = SEntMan.GetNetEntity(puddle);
            var reagent = Server.ResolveDependency<IPrototypeManager>().Index<ReagentPrototype>(Gel);
            Assert.That(reagent.EvaporationSpeed, Is.EqualTo(FixedPoint2.Zero));
            expectedColor = reagent.SubstanceColor.WithAlpha(.7f);
        });

        void AssertPuddle()
        {
            var tile = MapMan.GetTileRef(MapData.Grid, MapData.Grid.Comp, floor);
            Assert.That(puddles.TryGetPuddle(tile, out var puddle), Is.True);
            Assert.That(SEntMan.GetNetEntity(puddle), Is.EqualTo(netPuddle));
            Assert.That(solutions.TryGetSolution(puddle, "puddle", out _, out var actual), Is.True);
            Assert.That(actual!.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(actual.Volume, Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(SEntMan.HasComponent<EvaporationComponent>(puddle), Is.False);
            var appearance = SEntMan.System<SharedAppearanceSystem>();
            Assert.That(appearance.TryGetData(puddle, PuddleVisuals.CurrentVolume, out float fraction), Is.True);
            Assert.That(fraction, Is.EqualTo(.5f));
            Assert.That(appearance.TryGetData(puddle, PuddleVisuals.SolutionColor, out Color color), Is.True);
            Assert.That(color, Is.EqualTo(expectedColor));
        }

        await Server.WaitAssertion(AssertPuddle);
        await RunTicks(5);
        await Server.WaitAssertion(AssertPuddle);
        await RunSeconds(2);
        await Server.WaitAssertion(AssertPuddle);
        await Client.WaitAssertion(() =>
        {
            var sprite = CEntMan.GetComponent<SpriteComponent>(ToClient(netPuddle));
            Assert.That(sprite.Visible, Is.True);
            Assert.That(sprite[0].Visible, Is.True);
            Assert.That(sprite[0].RsiState.Name, Is.EqualTo("splatb"));
            Assert.That(sprite.Color.R, Is.EqualTo(expectedColor.R).Within(.01f));
            Assert.That(sprite.Color.G, Is.EqualTo(expectedColor.G).Within(.01f));
            Assert.That(sprite.Color.B, Is.EqualTo(expectedColor.B).Within(.01f));
            Assert.That(sprite.Color.A, Is.EqualTo(expectedColor.A).Within(.01f));
        });
    }
}
