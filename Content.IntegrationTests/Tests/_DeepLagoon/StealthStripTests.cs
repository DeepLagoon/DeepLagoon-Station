using System.Linq;
using Content.Client.UserInterface.Systems.Chat;
using Content.Shared._Goobstation.DoAfter;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Chat;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Strip.Components;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class StealthStripTests
{
    private static void Click(IEntityManager em, EntityUid user, EntityUid target, string slot, bool hand = false)
    {
        em.EventBus.RaiseLocalEvent(target, new StrippingSlotButtonPressed(slot, hand)
        {
            Actor = user,
            UiKey = StrippingUiKey.Key,
        });
    }

    private static DoAfterArgs[] Active(IEntityManager em, EntityUid user) =>
        em.GetComponent<DoAfterComponent>(user).DoAfters.Values
            .Where(d => !d.Cancelled && !d.Completed && d.Args.Event is StrippableDoAfterEvent)
            .Select(d => d.Args).ToArray();

    [Test]
    public async Task GlovesAndDexHandsGiveTheVictimTimeAndWarnOnlyForStartedAttempts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        var chat = pair.Client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
        EntityUid thief = default, victim = default, pen = default, tool = default, suit = default;
        string hand = null, pocketWarning = null, handWarning = null, suitWarning = null;

        await pair.Server.WaitAssertion(() =>
        {
            var body = em.System<SharedBodySystem>();
            var inv = em.System<InventorySystem>();
            var hands = em.System<SharedHandsSystem>();
            thief = em.SpawnEntity("MobHuman", map.GridCoords);
            victim = em.SpawnEntity("MobHuman", map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), victim);

            foreach (var side in new[] { BodyPartSymmetry.Left, BodyPartSymmetry.Right })
            {
                var arm = body.GetBodyChildrenOfType(thief, BodyPartType.Arm, symmetry: side).Single().Id;
                var (original, part) = body.GetBodyChildrenOfType(thief, BodyPartType.Hand, symmetry: side).Single();
                var slot = part.ParentSlot!.Value.Id;
                Assert.That(body.DetachPart(arm, slot, original), Is.True);
                Assert.That(body.AttachPart(arm, slot, em.SpawnEntity($"Dex{side}Hand", map.GridCoords)), Is.True);
            }

            EntityUid Equip(EntityUid wearer, string prototype, string slot)
            {
                var item = em.SpawnEntity(prototype, map.GridCoords);
                Assert.That(inv.TryEquip(wearer, item, slot, force: true), Is.True, slot);
                return item;
            }

            Equip(thief, "ThievingGloves", "gloves");
            Equip(victim, "ClothingUniformJumpsuitColorGrey", "jumpsuit");
            pen = Equip(victim, "Pen", "pocket1");
            suit = Equip(victim, "ClothingOuterHardsuitBasic", "outerClothing");
            tool = em.SpawnEntity("Screwdriver", map.GridCoords);
            Assert.That(hands.TryPickup(victim, tool), Is.True);
            Assert.That(hands.IsHolding(victim, tool, out var held), Is.True);
            hand = held!.Name;
            pocketWarning = Loc.GetString("dl-strip-theft-attempt", ("item", pen));
            handWarning = Loc.GetString("dl-strip-theft-attempt", ("item", tool));
            suitWarning = Loc.GetString("dl-strip-theft-attempt", ("item", suit));
        });
        await pair.RunTicksSync(5);

        await pair.Server.WaitAssertion(() =>
        {
            Click(em, thief, victim, "pocket1");
            Click(em, thief, victim, hand, hand: true);
            Click(em, thief, victim, "outerClothing");
            var other = em.SpawnEntity("MobHuman", map.GridCoords);
            var hat = em.SpawnEntity("ClothingHeadHatBeret", map.GridCoords);
            Assert.That(em.System<InventorySystem>().TryEquip(other, hat, "head", force: true), Is.True);
            Click(em, thief, other, "head");
            var action = Active(em, thief).Single();
            Assert.That(action.Used, Is.EqualTo(pen));
            Assert.That(action.Hidden, Is.True);
            Assert.That(action.Delay, Is.EqualTo(TimeSpan.FromSeconds(1)));
        });

        int CountWarnings(string message) => chat.History.Count(e =>
            e.Msg.Channel == ChatChannel.Server && e.Msg.Message == message && !e.Msg.HideChat);
        await pair.RunTicksSync(pair.Server.Timing.TickRate / 2);
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(CountWarnings(pocketWarning), Is.EqualTo(1));
            Assert.That(CountWarnings(handWarning), Is.Zero);
            Assert.That(CountWarnings(suitWarning), Is.Zero);
        });
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.System<InventorySystem>().TryGetSlotEntity(victim, "pocket1", out var item), Is.True);
            Assert.That(item, Is.EqualTo(pen));
        });
        await pair.RunTicksSync(pair.Server.Timing.TickRate / 2 + 3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.System<SharedHandsSystem>().IsHolding(thief, pen), Is.True);
            // Stacking the Thieving trait with the gloves can reduce the base delay to zero.
            em.EnsureComponent<ThievingComponent>(thief).TimeMultiplier = 0.5f;
            Click(em, thief, victim, hand, hand: true);
            Assert.That(Active(em, thief).Single().Delay, Is.EqualTo(TimeSpan.FromSeconds(1)));
            Click(em, thief, victim, hand, hand: true);
            Assert.That(Active(em, thief), Is.Empty);
            Assert.That(em.System<SharedHandsSystem>().IsHolding(victim, tool), Is.True);
            Click(em, thief, victim, "outerClothing");
            Assert.That(Active(em, thief).Single().Delay, Is.EqualTo(TimeSpan.FromSeconds(1)));
        });
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(CountWarnings(pocketWarning), Is.EqualTo(1));
            Assert.That(CountWarnings(handWarning), Is.EqualTo(1));
            Assert.That(CountWarnings(suitWarning), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OnlyStealthRemovalFromLivingTargetsIsRestricted()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var inv = em.System<InventorySystem>();
            var user = em.SpawnEntity("MobHuman", map.GridCoords);
            var target = em.SpawnEntity("MobHuman", map.GridCoords);
            var hat = em.SpawnEntity("ClothingHeadHatBeret", map.GridCoords);
            var suit = em.SpawnEntity("ClothingOuterHardsuitBasic", map.GridCoords);
            Assert.That(inv.TryEquip(target, hat, "head", force: true), Is.True);
            Assert.That(inv.TryEquip(target, suit, "outerClothing", force: true), Is.True);
            var speed = em.EnsureComponent<DoAfterDelayMultiplierComponent>(user);
            speed.Multiplier = 0.1f;
            Click(em, user, target, "head");
            Click(em, user, target, "outerClothing");
            var ordinary = Active(em, user);
            Assert.That(ordinary, Has.Length.EqualTo(2));
            Assert.That(ordinary.All(a => !a.Hidden && a.Delay < TimeSpan.FromSeconds(1)), Is.True);
            Click(em, user, target, "head");
            Click(em, user, target, "outerClothing");

            var gloves = em.SpawnEntity("ThievingGloves", map.GridCoords);
            Assert.That(inv.TryEquip(user, gloves, "gloves", force: true), Is.True);
            speed.Multiplier = 1f;
            Click(em, user, target, "outerClothing");
            Assert.That(Active(em, user).Single().Delay, Is.GreaterThan(TimeSpan.FromSeconds(1)));
            Click(em, user, target, "outerClothing");
            speed.Multiplier = 0.1f;
            var states = em.System<MobStateSystem>();
            states.ChangeMobState(target, MobState.Critical);
            Click(em, user, target, "head");
            Assert.That(Active(em, user).Single().Delay, Is.EqualTo(TimeSpan.FromSeconds(1)));
            Click(em, user, target, "head");
            states.ChangeMobState(target, MobState.Dead);
            Click(em, user, target, "head");
            Click(em, user, target, "outerClothing");
            var looting = Active(em, user);
            Assert.That(looting, Has.Length.EqualTo(2));
            Assert.That(looting.All(a => a.Hidden && a.Delay < TimeSpan.FromSeconds(1)), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
