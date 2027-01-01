using System.Linq;
using System.Numerics;
using Content.Client.UserInterface.Controls;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Maths;
using Content.Client.Botany;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Robust.Client.GameObjects;
using Robust.Shared.Containers;
using Content.Shared.Botany.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Item;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorMountTests : InteractionTest
{
    [Test]
    public async Task SocketRejectsOtherItemsAndRestoresSpritesOnEjectOrModuleDeletion()
    {
        var analyzer = await SpawnTarget("PlantAnalyzer");
        await Server.WaitAssertion(() =>
        {
            var device = ToServer(analyzer);
            var slots = SEntMan.System<ItemSlotsSystem>();
            var appearance = SEntMan.System<SharedAppearanceSystem>();
            var item = SEntMan.GetComponent<ItemComponent>(device);
            const string socket = PlantSelectorModuleComponent.SlotId;
            var coords = SEntMan.GetCoordinates(TargetCoords);
            var wrong = SEntMan.SpawnEntity("PlantAnalyzer", coords);
            var module = SEntMan.SpawnEntity("PlantSelector", coords);

            void AssertMounted(bool expected)
            {
                Assert.That(appearance.TryGetData<bool>(device, PlantSelectorMountVisuals.Installed, out var shown), Is.True);
                Assert.That(shown, Is.EqualTo(expected));
                Assert.That(item.HeldPrefix, Is.EqualTo(expected ? "mounted" : null));
            }

            AssertMounted(false);
            Assert.That(slots.TryInsert(device, socket, wrong, null), Is.False);
            Assert.That(slots.TryInsert(device, socket, module, null), Is.True);
            AssertMounted(true);
            Assert.That(slots.TryEject(device, socket, null, out var returned), Is.True);
            Assert.That(returned, Is.EqualTo(module));
            AssertMounted(false);
            Assert.That(slots.TryInsert(device, socket, module, null), Is.True);
            SEntMan.DeleteEntity(module);
            AssertMounted(false);
        });
    }

    [Test]
    public async Task ClientMountVisualsFollowResolvedSocketRatherThanEarlyAppearance()
    {
        await Client.WaitAssertion(() =>
        {
            var coords = CEntMan.GetCoordinates(TargetCoords);
            var device = CEntMan.SpawnEntity("PlantAnalyzer", coords);
            var module = CEntMan.SpawnEntity("PlantSelector", coords);
            try
            {
                var slots = CEntMan.System<ItemSlotsSystem>();
                var appearance = CEntMan.System<SharedAppearanceSystem>();
                var visualizer = CEntMan.System<PlantSelectorMountVisualizerSystem>();
                const string socket = PlantSelectorModuleComponent.SlotId;

                // Simulate the independent appearance flag arriving before local
                // container state: no visual duplicate while the socket is still empty.
                appearance.SetData(device, PlantSelectorMountVisuals.Installed, true);
                visualizer.FrameUpdate(0f);
                AssertClientVisual(CEntMan, device, false);
                Assert.That(slots.TryInsert(device, socket, module, null), Is.True);
                AssertClientVisual(CEntMan, device, true);

                // Conversely the false flag must not hide a module whose local
                // container is still occupied. Eject updates the real layers immediately.
                appearance.SetData(device, PlantSelectorMountVisuals.Installed, false);
                visualizer.FrameUpdate(0f);
                AssertClientVisual(CEntMan, device, true);
                Assert.That(slots.TryEject(device, socket, null, out var returned), Is.True);
                Assert.That(returned, Is.EqualTo(module));
                AssertClientVisual(CEntMan, device, false);
                Assert.That(slots.TryInsert(device, socket, module, null), Is.True);
                AssertClientVisual(CEntMan, device, true);
                Assert.That(slots.TryEject(device, socket, null, out _), Is.True);
                AssertClientVisual(CEntMan, device, false);
            }
            finally
            {
                CEntMan.DeleteEntity(module);
                CEntMan.DeleteEntity(device);
            }
        });
    }

    [Test]
    public async Task MountedAnalyzerInSameSlotKeepsGeometryAndUsesLiveLayers()
    {
        await Client.WaitAssertion(() =>
        {
            var coords = CEntMan.GetCoordinates(TargetCoords);
            var device = CEntMan.SpawnEntity("PlantAnalyzer", coords);
            var module = CEntMan.SpawnEntity("PlantSelector", coords);
            using var slot = new SlotButton();
            try
            {
                var slots = CEntMan.System<ItemSlotsSystem>();
                var sprites = CEntMan.System<SpriteSystem>();
                var sprite = CEntMan.GetComponent<SpriteComponent>(device);
                var view = slot.Children.OfType<SpriteView>().Single(v => v != slot.HoverSpriteView);
                var available = new Vector2(64f, 64f);
                slot.SetEntity(device);
                view.Measure(available);
                Assert.That(view.IsMeasureValid, Is.True);
                Assert.That(view.Sprite, Is.SameAs(sprite));
                var unmountedBox = sprites.CalculateBounds((device, sprite), Vector2.Zero,
                    view.WorldRotation ?? Angle.Zero, view.EyeRotation).CalcBoundingBox();

                void Check(bool mounted)
                {
                    // Same real sprite reference is used by Draw; toggling the existing
                    // layers does not change the RSI canvas or the view's measured geometry.
                    AssertClientVisual(CEntMan, device, mounted);
                    Assert.That(view.Sprite, Is.SameAs(sprite));
                    Assert.That(sprites.CalculateBounds((device, sprite), Vector2.Zero,
                        view.WorldRotation ?? Angle.Zero, view.EyeRotation).CalcBoundingBox(), Is.EqualTo(unmountedBox));
                    slot.SetEntity(device);
                    Assert.That(view.IsMeasureValid, Is.True, "Identical geometry must not force another measure.");
                }

                Check(false);
                Assert.That(slots.TryInsert(device, PlantSelectorModuleComponent.SlotId, module, null), Is.True);
                Check(true);
                Assert.That(slots.TryEject(device, PlantSelectorModuleComponent.SlotId, null, out var returned), Is.True);
                Assert.That(returned, Is.EqualTo(module));
                Check(false);

                // Empty slots have no sprite to render. Changing the UID uses the
                // existing SpriteView path and invalidates the next measure.
                slot.SetEntity(null);
                Assert.That(view.Entity, Is.Null);
                Assert.That(view.Sprite, Is.Null);
                slot.SetEntity(module);
                Assert.That(view.Sprite, Is.SameAs(CEntMan.GetComponent<SpriteComponent>(module)));
                Assert.That(view.IsMeasureValid, Is.False);
            }
            finally
            {
                CEntMan.DeleteEntity(module);
                CEntMan.DeleteEntity(device);
            }
        });
    }

    internal static void AssertClientVisual(IEntityManager entities, EntityUid device, bool mounted)
    {
        var sprite = entities.GetComponent<SpriteComponent>(device);
        var spriteSystem = entities.System<SpriteSystem>();
        Assert.That(sprite.LayerData.Count, Is.EqualTo(4), "Mount changes existing layers, never adds a sprite.");
        Assert.That(spriteSystem.TryGetLayer(device, PlantSelectorMountVisualizerSystem.BodyLayer, out var body, logMissing: true), Is.True);
        Assert.That(spriteSystem.TryGetLayer(device, PlantSelectorMountVisualizerSystem.GlowLayer, out var glow, logMissing: true), Is.True);
        Assert.That(body!.Visible, Is.EqualTo(mounted));
        Assert.That(glow!.Visible, Is.EqualTo(mounted));
        Assert.That(entities.GetComponent<ItemComponent>(device).HeldPrefix, Is.EqualTo(mounted ? "mounted" : null));
    }
}

[TestFixture]
public sealed class PlantSelectorMountHandVisualTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task NativeTwoHandInteractionTransfersExactlyOneModuleAndRestoresClientVisuals()
    {
        var analyzer = await SpawnTarget("PlantAnalyzer");
        NetEntity moduleNet = default;
        const string socket = PlantSelectorModuleComponent.SlotId;
        await Server.WaitAssertion(() =>
        {
            var device = ToServer(analyzer);
            var active = Hands.ActiveHand!;
            // InteractionTest.Setup deliberately removes all but one body hand.
            HandSys.AddHand(SPlayer, "selector-test-hand",
                active.Location == HandLocation.Left ? HandLocation.Right : HandLocation.Left, Hands);
            var other = Hands.Hands.Values.First(h => h.Name != active.Name);
            var coords = SEntMan.GetCoordinates(TargetCoords);
            var module = SEntMan.SpawnEntity("PlantSelector", coords);
            moduleNet = SEntMan.GetNetEntity(module);
            Assert.That(HandSys.TryPickup(SPlayer, device, other, false, false, Hands), Is.True);
            Assert.That(HandSys.TryPickup(SPlayer, module, active, false, false, Hands), Is.True);
            Assert.That(active.HeldEntity, Is.EqualTo(module));
            Assert.That(other.HeldEntity, Is.EqualTo(device));

            // Same native InteractUsing path as clicking one held item with another.
            var use = new InteractUsingEvent(SPlayer, module, device, coords);
            SEntMan.EventBus.RaiseLocalEvent(device, use);
            Assert.That(use.Handled, Is.True);
            var slots = SEntMan.System<ItemSlotsSystem>();
            Assert.That(slots.TryGetSlot(device, socket, out var slot), Is.True);
            Assert.That(slot!.Item, Is.EqualTo(module));
            Assert.That(active.HeldEntity, Is.Null);
            Assert.That(other.HeldEntity, Is.EqualTo(device));
            Assert.That(HandSys.IsHolding(SPlayer, module), Is.False);
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainingContainer((module, null, null), out var actual), Is.True);
            Assert.That(actual!.Owner, Is.EqualTo(device));
            Assert.That(actual.ID, Is.EqualTo(socket));
        });
        await RunTicks(5);
        await Client.WaitAssertion(() =>
        {
            var device = ToClient(analyzer);
            PlantSelectorMountTests.AssertClientVisual(CEntMan, device, true);
            var hands = CEntMan.GetComponent<HandsComponent>(CPlayer);
            Assert.That(hands.Hands.Values.Any(h => h.HeldEntity is { } held && CEntMan.GetNetEntity(held) == moduleNet), Is.False);
        });
        await Server.WaitAssertion(() =>
        {
            var device = ToServer(analyzer);
            var module = SEntMan.GetEntity(moduleNet);
            var slots = SEntMan.System<ItemSlotsSystem>();
            Assert.That(slots.TryGetSlot(device, socket, out var slot), Is.True);
            Assert.That(slots.TryEjectToHands(device, slot!, SPlayer), Is.True);
            Assert.That(slot!.Item, Is.Null);
            Assert.That(HandSys.IsHolding(SPlayer, module), Is.True);
        });
        await RunTicks(5);
        await Client.WaitAssertion(() =>
        {
            var device = ToClient(analyzer);
            PlantSelectorMountTests.AssertClientVisual(CEntMan, device, false);
            var hands = CEntMan.GetComponent<HandsComponent>(CPlayer);
            Assert.That(hands.Hands.Values.Count(h => h.HeldEntity is { } held && CEntMan.GetNetEntity(held) == moduleNet), Is.EqualTo(1));
        });
    }
}
