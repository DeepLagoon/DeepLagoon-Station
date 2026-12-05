using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server.Cargo.Systems;
using Content.Server.Effects;
using Content.Shared.Cargo.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Hands.Components;
using Content.Shared.Inventory;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Serilog.Events;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class LiveRoundErrorRegressionTests
{
    private sealed class Errors : ILogHandler
    {
        public readonly ConcurrentQueue<string> Messages = new();
        public void Log(string sawmillName, LogEvent message)
        {
            if (message.Level >= LogEventLevel.Error)
                Messages.Enqueue(sawmillName + ": " + message.RenderMessage());
        }
    }

    [Test]
    public async Task InvalidMeleeCoordinatesAndDeletedEffectTargetsDoNotLogErrors()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var user = em.SpawnEntity("MobHuman", map.GridCoords);
            var target = em.SpawnEntity(null, new EntityCoordinates(map.Grid.Owner, new Vector2(.5f, 0)));
            var damage = em.AddComponent<DamageableComponent>(target);
            em.System<SharedCombatModeSystem>().SetInCombatMode(user, true);
            var weapon = em.GetComponent<MeleeWeaponComponent>(user);
            var melee = em.System<SharedMeleeWeaponSystem>();
            var removed = em.SpawnEntity(null, map.GridCoords);
            em.DeleteEntity(removed);
            var logger = pair.Server.ResolveDependency<ILogManager>().RootSawmill;
            var errors = new Errors();
            logger.AddHandler(errors);
            try
            {
                // Exercise the common network-event path too: local helpers validate before conversion.
                var attack = typeof(SharedMeleeWeaponSystem).GetMethod("AttemptAttack", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var invalid = new HeavyAttackEvent(em.GetNetEntity(user), [], new NetCoordinates(NetEntity.Invalid, Vector2.Zero));
                Assert.That(attack.Invoke(melee, [user, user, weapon, invalid, null, null]), Is.EqualTo(false));
                var nonFinite = new HeavyAttackEvent(em.GetNetEntity(user), [],
                    new NetCoordinates(em.GetNetEntity(map.Grid.Owner), new Vector2(float.NaN, 0)));
                Assert.That(attack.Invoke(melee, [user, user, weapon, nonFinite, null, null]), Is.EqualTo(false));
                Assert.That(melee.AttemptHeavyAttack(user, user, weapon, [], new EntityCoordinates(removed, Vector2.Zero)), Is.False);
                Assert.That(melee.AttemptHeavyAttack(user, user, weapon, [], new EntityCoordinates(map.Grid.Owner, new Vector2(float.NaN, 0))), Is.False);
                melee.AttemptLightAttackMiss(user, user, weapon, new EntityCoordinates(removed, Vector2.Zero));
                em.System<ColorFlashEffectSystem>().RaiseEffect(Color.Red, [removed, target], Filter.Empty());
                em.System<ColorFlashEffectSystem>().RaiseEffect(Color.Red, [removed], Filter.Empty());

                var previousDamage = damage.TotalDamage;
                Assert.That(melee.AttemptLightAttack(user, user, weapon, target), Is.True);
                Assert.That(damage.TotalDamage, Is.GreaterThan(previousDamage), "Valid attacks must still deal damage.");
                Assert.That(errors.Messages, Is.Empty);
            }
            finally
            {
                logger.RemoveHandler(errors);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ClothingQueriesTolerateOrdinaryItemsAndRemovedActions()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var ordinary = em.SpawnEntity("ClothingUniformJumpskirtMercenary", map.GridCoords);
            var user = em.SpawnEntity("MobHuman", map.GridCoords);
            var control = em.SpawnEntity("ClothingOuterHardsuitEngineering", map.GridCoords);
            var comp = em.GetComponent<ToggleableClothingComponent>(control);
            var actionField = typeof(ToggleableClothingComponent).GetField(nameof(ToggleableClothingComponent.ActionEntity))!;
            if (actionField.GetValue(comp) is EntityUid action)
                em.DeleteEntity(action);
            var system = em.System<ToggleableClothingSystem>();
            var logger = pair.Server.ResolveDependency<ILogManager>().RootSawmill;
            var errors = new Errors();
            logger.AddHandler(errors);
            try
            {
                Assert.That(system.GetAttachedToggleStatus(ordinary), Is.EqualTo(ToggleableClothingAttachedStatus.NoneToggled));
                Assert.That(system.GetAttachedClothingsList(ordinary), Is.Null);
                var verbs = new GetVerbsEvent<EquipmentVerb>(user, control, null, em.GetComponent<HandsComponent>(user), true, true, true, []);
                em.EventBus.RaiseLocalEvent(control, new InventoryRelayedEvent<GetVerbsEvent<EquipmentVerb>>(verbs));
                Assert.That(verbs.Verbs, Is.Empty);
                Assert.That(errors.Messages, Is.Empty);
            }
            finally
            {
                logger.RemoveHandler(errors);
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MutatingAppraisalCollectionsAbortsAndFreshRetryHasFullPrice(bool containerContents)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var pricing = em.System<PricingSystem>();
            EntityUid Item(double value)
            {
                var uid = em.SpawnEntity(null, map.GridCoords);
                em.AddComponent<StaticPriceComponent>(uid).Price = value;
                return uid;
            }
            var parent = Item(100);
            var nested = Item(30);
            var containers = em.System<SharedContainerSystem>();
            var box = containers.EnsureContainer<Container>(parent, "appraisal-race");
            var extra = em.SpawnEntity(null, new EntityCoordinates(map.MapUid, Vector2.Zero));
            em.AddComponent<StaticPriceComponent>(extra).Price = 50;
            if (containerContents)
                Assert.That(containers.Insert(nested, box), Is.True);
            var published = false;
            using (var steps = pricing.AppraiseGridSteps(map.Grid.Owner, _ => published = true).GetEnumerator())
            {
                Assert.That(steps.MoveNext(), Is.True);
                if (containerContents)
                {
                    Assert.That(steps.MoveNext(), Is.True, "Enter the container before changing its membership.");
                    Assert.That(containers.Insert(extra, box), Is.True);
                }
                else
                    Item(50);

                Assert.Throws<AppraisalInvalidatedException>(() => { while (steps.MoveNext()) { } });
                Assert.That(published, Is.False, "A cancelled valuation must never publish a partial price.");
            }

            double? retried = null;
            foreach (var _ in pricing.AppraiseGridSteps(map.Grid.Owner, value => retried = value)) { }
            Assert.That(retried, Is.EqualTo(pricing.AppraiseGrid(map.Grid.Owner)));
        });
        await pair.CleanReturnAsync();
    }
}
