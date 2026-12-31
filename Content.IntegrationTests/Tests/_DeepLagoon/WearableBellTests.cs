#nullable enable
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.LustWish;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Movement.Events;
using Content.Shared.Verbs;
using Robust.Shared.Audio.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class WearableBellTests
{
    private const string BlueMoon = "/Audio/_DeepLagoon/LustWish/collarbell";
    private const string Short = "/Audio/_DeepLagoon/LustWish/bell_little_shake_short.ogg";
    private const string Classic = "/Audio/Effects/Footsteps/bells";

    [Test]
    public async Task MenuFollowsTheCollarAndOnlyPreviewsForItsUser()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var sessions = await pair.Server.AddDummySessions(2);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var hands = e.System<SharedHandsSystem>();
            var inventory = e.System<InventorySystem>();
            var verbs = e.System<SharedVerbSystem>();
            var coords = new EntityCoordinates(map.Grid, new Vector2(.5f, .5f));
            var holder = e.SpawnAttachedTo("MobHuman", coords);
            var wearer = e.SpawnAttachedTo("MobHuman", coords);
            foreach (var session in sessions)
                pair.Server.PlayerMan.SetStatus(session, Robust.Shared.Enums.SessionStatus.InGame);
            pair.Server.PlayerMan.SetAttachedEntity(sessions[0], holder);
            pair.Server.PlayerMan.SetAttachedEntity(sessions[1], wearer);

            var item = e.SpawnAttachedTo("DLLustWishBellCollar", coords);
            var bell = e.GetComponent<WearableBellComponent>(item);
            var category = Loc.GetString("dl-bell-sound");
            Verb[] Menu(EntityUid user) => verbs.GetLocalVerbs(item, user, typeof(Verb))
                .Where(v => v.Category?.Text == category).ToArray();

            var labels = new[] { "dl-bell-sound-1", "dl-bell-sound-2", "dl-bell-sound-3", "dl-bell-sound-silent" }
                .Select(key => Loc.GetString(key)).ToArray();
            void CheckMenu(EntityUid user, int selected)
            {
                var expected = labels.ToArray();
                expected[selected] = Loc.GetString("dl-bell-sound-selected", ("name", labels[selected]));
                Assert.That(Menu(user).Select(v => v.Text), Is.EqualTo(expected));
            }

            void Choose(EntityUid user, int index, string? path)
            {
                var before = e.EntityQuery<AudioComponent>().ToHashSet();
                verbs.ExecuteVerb(Menu(user)[index], user, item);
                CheckMenu(user, index);
                var added = e.EntityQuery<AudioComponent>().Where(a => !before.Contains(a)).ToArray();
                if (path == null)
                {
                    Assert.That(added, Is.Empty);
                    return;
                }

                var preview = added.Single();
                Assert.That(preview.FileName, Does.StartWith(path));
                Assert.That(preview.IncludedEntities, Is.EquivalentTo(new[] { user }));
            }

            Assert.That(Menu(holder), Is.Empty);
            Assert.That(hands.TryPickupAnyHand(holder, item), Is.True);
            Assert.That(Menu(wearer), Is.Empty);
            CheckMenu(holder, 0);
            Choose(holder, 0, BlueMoon);
            Choose(holder, 1, Short);
            var stale = Menu(holder)[3];
            Assert.That(hands.TryDrop(holder, item), Is.True);
            Assert.That(inventory.TryEquip(wearer, item, "neck", force: true), Is.True);
            Assert.That(Menu(holder), Is.Empty);
            stale.Act!();
            Assert.That(bell.Sound, Is.EqualTo(BellSound.Short));
            CheckMenu(wearer, 1);
            var countdown = e.GetComponent<BellWearerComponent>(wearer);
            countdown.StepsRemaining = 2;
            Choose(wearer, 3, null);
            Choose(wearer, 2, Classic);
            Assert.That(countdown.StepsRemaining, Is.EqualTo(2));
            Assert.That(inventory.TryUnequip(wearer, "neck", force: true), Is.True);
            Assert.That(hands.TryPickupAnyHand(holder, item), Is.True);
            CheckMenu(holder, 2);

            foreach (var session in sessions)
                pair.Server.PlayerMan.SetAttachedEntity(session, null);
        });
        await pair.Server.WaitPost(() => pair.Server.EntMan.DeleteEntity(map.MapUid));
        await pair.ReallyBeIdle();
        await pair.Server.RemoveAllDummySessions();
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task StepRingsExactlyOneUnmutedCollarOrNone()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var inventory = e.System<InventorySystem>();
            var coords = new EntityCoordinates(map.Grid, new Vector2(.5f, .5f));
            var body = e.SpawnAttachedTo("MobHuman", coords);

            WearableBellComponent Equip(string id, string slot)
            {
                var item = e.SpawnAttachedTo(id, coords);
                Assert.That(inventory.TryEquip(body, item, slot, force: true), Is.True);
                var bell = e.GetComponent<WearableBellComponent>(item);
                Assert.That(bell.Sound, Is.EqualTo(BellSound.BlueMoon));
                return bell;
            }

            var first = Equip("ClothingNeckBellCollar", "neck");
            var second = Equip("DLLustWishBellCollar", "neck2");
            var third = Equip("DLLustWishCowCollar", "neck3");
            var wearer = e.GetComponent<BellWearerComponent>(body);

            string? NextRing(bool silent = false)
            {
                var before = e.EntityQuery<AudioComponent>().ToHashSet();
                var steps = wearer.StepsRemaining;
                Assert.That(steps, Is.InRange(3, 5));
                for (var i = 0; i < steps; i++)
                {
                    var step = new FootstepTakenEvent();
                    e.EventBus.RaiseLocalEvent(body, ref step);
                    if (i < steps - 1 || silent)
                        Assert.That(e.EntityQuery<AudioComponent>().All(before.Contains), Is.True);
                }

                if (silent)
                    return null;

                var (sound, transform) = e.EntityQuery<AudioComponent, TransformComponent>()
                    .Single(entry => !before.Contains(entry.Item1));
                Assert.That(sound.IncludedEntities, Is.Null);
                Assert.That(transform.ParentUid, Is.EqualTo(body));
                Assert.That(sound.Params.Volume, Is.EqualTo(-5f));
                return sound.FileName;
            }

            Assert.That(NextRing(), Does.StartWith(BlueMoon));
            first.Sound = BellSound.Silent;
            second.Sound = BellSound.Short;
            third.Sound = BellSound.Silent;
            Assert.That(NextRing(), Is.EqualTo(Short));
            second.Sound = BellSound.Silent;
            NextRing(silent: true);
            third.Sound = BellSound.Classic;
            Assert.That(NextRing(), Does.StartWith(Classic));

            second.Sound = BellSound.Short;
            pair.Server.ResolveDependency<IRobustRandom>().SetSeed(1234);
            var rings = Enumerable.Range(0, 16).Select(_ => NextRing()!).ToArray();
            Assert.That(rings, Does.Contain(Short));
            Assert.That(rings.Any(path => path.StartsWith(Classic, StringComparison.Ordinal)), Is.True);
            Assert.That(rings.All(path => path == Short || path.StartsWith(Classic, StringComparison.Ordinal)), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
