using System.Linq;
using Content.Client.UserInterface.Controls;
using Content.Client.Weapons.Ranged.Components;
using Content.Server._DeepLagoon.Currency;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Shared._DeepLagoon.ItemRepaint;
using Content.Shared._DeepLagoon.Radial;
using Content.Shared.Administration;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class RatelRepaintTests
{
    private const ItemRepaintUiKey Key = ItemRepaintUiKey.Key;
    private const string Modern = "/_DeepLagoon/Objects/Weapons/Guns/LMGs/Ratel/";
    private const string Classic = "/_Mono/Objects/Weapons/Guns/LMGs/ratel/";

    [Test]
    public async Task FreeRepaintPreservesTheGunAndChangesHeldAndWornSprites()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var hands = em.System<SharedHandsSystem>();
        var slots = em.System<ItemSlotsSystem>();
        var ui = em.System<SharedUserInterfaceSystem>();
        var inventory = em.System<InventorySystem>();
        var session = server.PlayerMan.Sessions.Single();
        EntityUid user = default, gun = default;
        NetEntity netUser = default, netGun = default;
        EntityUid? magazine = null, chamber = null, optic = null;

        Verb Repaint() => em.System<SharedVerbSystem>().GetLocalVerbs(gun, user, typeof(Verb))
            .SingleOrDefault(v => v.Text == Loc.GetString("dl-item-repaint-verb"));

        EntityUid? Part(string id) => slots.TryGetSlot(gun, id, out var slot) ? slot.Item : null;

        void Take(int count)
        {
            var take = new TakeAmmoEvent(count, [], map.GridCoords, user);
            em.EventBus.RaiseLocalEvent(gun, take);
            Assert.That(take.Ammo, Has.Count.EqualTo(count));
        }

        async Task Select(int index)
        {
            await server.WaitAssertion(() =>
            {
                var verb = Repaint();
                Assert.That(verb, Is.Not.Null);
                verb.Act();
                Assert.That(ui.TryGetUiState<AnchoredRadialState>(gun, Key, out var state), Is.True);
                Assert.That(state.Choices.Select(c => c.Id), Is.EqualTo(new[] { 0, 1 }));
                Assert.That(state.Choices.Single(c => c.Selected).Id, Is.EqualTo(1 - index));
            });
            await pair.RunTicksSync(10);
            await pair.Client.WaitAssertion(() =>
            {
                var client = pair.Client.EntMan;
                var clientUi = client.System<SharedUserInterfaceSystem>();
                var uid = client.GetEntity(netGun);
                Assert.That(clientUi.TryGetOpenUi<AnchoredRadialBoundUserInterface>(uid, Key, out _), Is.True);
                clientUi.ClientSendUiMessage(uid, Key, new RadialSelection(index));
            });
        }

        async Task Check(string folder, string pose, string mag, string body = "base")
        {
            await pair.RunTicksSync(12);
            await pair.Client.WaitAssertion(() =>
            {
                var client = pair.Client.EntMan;
                var uid = client.GetEntity(netGun);
                var sprite = client.GetComponent<SpriteComponent>(uid);
                var sprites = client.System<SpriteSystem>();
                Assert.That(sprite.BaseRSI.Path.ToString(), Does.EndWith(folder + "Ratel-icon.rsi"));
                var baseLayer = sprite.LayerData[sprites.LayerMapGet((uid, sprite), GunVisualLayers.Base)];
                Assert.That(baseLayer.State.ToString(), Is.EqualTo(body));
                var layer = sprite.LayerData[sprites.LayerMapGet((uid, sprite), GunVisualLayers.Mag)];
                Assert.That(layer.Visible, Is.EqualTo(mag != null));
                if (mag != null)
                {
                    Assert.That(layer.State.ToString(), Is.EqualTo(mag));
                    Assert.That(layer.ActualRsi, Is.SameAs(sprite.BaseRSI));
                    Assert.That(layer.ActualState, Is.Not.Null);
                }
                var scope = sprite.LayerData[sprites.LayerMapGet((uid, sprite), "opticAttachment")];
                Assert.That(scope.Visible, Is.True);
                Assert.That(scope.State.ToString(), Is.EqualTo("optic8x"));
                Assert.That(scope.ActualRsi, Is.SameAs(sprite.BaseRSI));
                var wearer = client.GetComponent<SpriteComponent>(client.GetEntity(netUser));
                var displayed = wearer.LayerData.Where(l => l.Visible &&
                    l.State.ToString()?.StartsWith(pose, StringComparison.Ordinal) == true);
                Assert.That(displayed.Select(l => l.ActualRsi?.Path.ToString()),
                    Has.Some.EndsWith(folder + "Ratel-inhands.rsi"), pose);
            });
        }

        await server.WaitAssertion(() =>
        {
            user = em.SpawnAtPosition("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(session, user);
            if (server.ResolveDependency<IAdminManager>().GetAdminData(session, true) is { } admin)
                admin.Flags &= ~AdminFlags.Host;
            em.System<LagoonEconomySystem>().Remember(session, new LagoonEconomySnapshot(0,
                new LagoonEconomyState { Revision = long.MaxValue, PassTier = 0 }));
            gun = em.SpawnAtPosition("WeaponLMGRatel", map.GridCoords);
            netGun = em.GetNetEntity(gun);
            netUser = em.GetNetEntity(user);
            Assert.That(Repaint(), Is.Null);
            Assert.That(hands.TryPickup(user, gun), Is.True);
            em.System<SharedGunSystem>().SetBoltClosed(gun, em.GetComponent<ChamberMagazineAmmoProviderComponent>(gun), true);
            magazine = Part("gun_magazine");
            chamber = Part("gun_chamber");
            optic = Part("attachment_optic");
            Assert.That(magazine, Is.Not.Null);
            Assert.That(chamber, Is.Not.Null);
            Assert.That(optic, Is.Not.Null);
        });
        await Check(Modern, "inhand-", "mag-3");
        await Select(1);
        await Check(Classic, "inhand-", "mag-3");
        await server.WaitAssertion(() =>
        {
            Assert.That(Part("gun_magazine"), Is.EqualTo(magazine));
            Assert.That(Part("gun_chamber"), Is.EqualTo(chamber));
            Assert.That(Part("attachment_optic"), Is.EqualTo(optic));
            Assert.That(em.System<SharedWieldableSystem>().TryWield(gun, em.GetComponent<WieldableComponent>(gun), user), Is.True);
            Take(1);
        });
        await Check(Classic, "wielded-inhand-", "mag-2");
        await server.WaitAssertion(() =>
        {
            Assert.That(em.System<SharedWieldableSystem>().TryUnwield(gun, em.GetComponent<WieldableComponent>(gun), user, force: true), Is.True);
            Assert.That(hands.TryDrop(user, gun), Is.True);
            Assert.That(inventory.TryEquip(user, gun, "back", force: true), Is.True);
            Assert.That(Repaint(), Is.Null);
        });
        await Check(Classic, "equipped-BACKPACK", "mag-2");
        await server.WaitAssertion(() =>
        {
            Assert.That(inventory.TryUnequip(user, "back", force: true), Is.True);
            Assert.That(inventory.TryEquip(user, gun, "suitstorage", force: true), Is.True);
        });
        await Check(Classic, "equipped-SUITSTORAGE", "mag-2");
        await server.WaitAssertion(() =>
        {
            Assert.That(inventory.TryUnequip(user, "suitstorage", force: true), Is.True);
            Assert.That(hands.TryPickup(user, gun), Is.True);
        });
        await Select(0);
        await Check(Modern, "inhand-", "mag-2");
        await server.WaitAssertion(() => Take(29));
        await Check(Modern, "inhand-", "mag-1");
        await server.WaitAssertion(() => Take(30));
        await Check(Modern, "inhand-", "mag-0");
        await Select(1);
        await Check(Classic, "inhand-", "mag-0");
        await server.WaitAssertion(() =>
        {
            em.System<SharedGunSystem>().SetBoltClosed(gun, em.GetComponent<ChamberMagazineAmmoProviderComponent>(gun), false);
            Assert.That(slots.TryEject(gun, "gun_magazine", null, out _), Is.True);
        });
        await Check(Classic, "inhand-", null, "bolt-open");
        await Select(0);
        await Check(Modern, "inhand-", null, "bolt-open");
        await pair.CleanReturnAsync();
    }
}
