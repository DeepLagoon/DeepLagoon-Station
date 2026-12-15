#nullable enable
using System.Collections.Generic;
using Content.Server.Kitchen.EntitySystems;
using Content.Shared.Damage.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Kitchen.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Body;

/// <summary>
///     Regression test for meat spikes: spiking a corpse has to consume the body, and once the
///     meat is collected the spike must accept the next corpse again.
/// </summary>
[TestFixture]
public sealed class KitchenSpikeTest
{
    [Test]
    [TestCase("MobMonkey")]
    [TestCase("MobHuman")]
    public async Task SpikedCorpseIsConsumedAndSpikeIsReusable(string mob)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var coords = map.MapCoords;

        EntityUid spike = default;
        EntityUid user = default;
        EntityUid knife = default;
        EntityUid victim = default;

        await server.WaitPost(() =>
        {
            // Stand the user away from the spike: a do-after breaks on movement, and spawning
            // two mobs on the same tile makes physics push them apart.
            spike = entMan.SpawnEntity("KitchenSpike", coords);
            user = entMan.SpawnEntity("MobHuman", coords.Offset(1, 0));
            knife = entMan.SpawnEntity("KitchenKnife", coords.Offset(1, 0));
            victim = entMan.SpawnEntity(mob, coords.Offset(2, 0));

            // The test map has no atmosphere, so an unprotected user suffocates and dies while
            // waiting for the do-after. That cancels later do-afters via RequireCanInteract.
            entMan.System<SharedGodmodeSystem>().EnableGodmode(user);

            entMan.System<MobStateSystem>().ChangeMobState(victim, MobState.Dead);
        });

        var spikeSystem = server.System<KitchenSpikeSystem>();

        var started = false;
        await server.WaitPost(() => started = spikeSystem.TrySpike(spike, user, victim));
        Assert.That(started, Is.True, "TrySpike refused a dead butcherable mob");

        await WaitForDeletion(victim);

        Assert.That(await IsDeleted(victim), Is.True,
            $"{mob} body survived the spike and stayed on the hook");

        // Collect all the meat with a knife. Five pieces per corpse, plus slack.
        for (var i = 0; i < 10; i++)
        {
            await server.WaitPost(() =>
            {
                var ev = new InteractUsingEvent(user, knife, spike,
                    entMan.GetComponent<TransformComponent>(spike).Coordinates);
                entMan.EventBus.RaiseLocalEvent(spike, ev);
            });

            await server.WaitRunTicks(2);
        }

        var meatLeftAfterCollection = -1;
        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<KitchenSpikeComponent>(spike);
            meatLeftAfterCollection = comp.PrototypesToSpawn?.Count ?? -2;
        });

        Assert.That(meatLeftAfterCollection, Is.EqualTo(0),
            $"{mob}: knife did not empty the spike, {meatLeftAfterCollection} pieces left");

        // Collecting the meat must free the spike for the next corpse.
        EntityUid second = default;
        await server.WaitPost(() =>
        {
            second = entMan.SpawnEntity(mob, coords.Offset(2, 0));
            entMan.System<MobStateSystem>().ChangeMobState(second, MobState.Dead);
        });

        var restarted = false;
        await server.WaitPost(() => restarted = spikeSystem.TrySpike(spike, user, second));
        Assert.That(restarted, Is.True,
            $"{mob}: spike stayed unusable after the meat was collected");

        await WaitForDeletion(second);
        Assert.That(await IsDeleted(second), Is.True,
            $"{mob}: second corpse was not consumed");

        await pair.CleanReturnAsync();

        async Task<bool> IsDeleted(EntityUid uid)
        {
            var deleted = false;
            await server.WaitPost(() => deleted = entMan.Deleted(uid));
            return deleted;
        }

        // SpikeDelay is 7s and the default ButcherDelay is 8s, so the do-after needs roughly
        // 15s of game time. 25 ticks per iteration at 60 TPS is a bit under half a second.
        async Task WaitForDeletion(EntityUid uid)
        {
            for (var i = 0; i < 120; i++)
            {
                if (await IsDeleted(uid))
                    return;

                await server.WaitRunTicks(25);
            }
        }
    }
}
