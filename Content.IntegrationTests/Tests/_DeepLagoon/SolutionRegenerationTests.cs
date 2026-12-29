using System;
using Content.Server.Chemistry.Components;
using Content.Server.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class SolutionRegenerationTests
{
    [Test]
    public async Task OnlyAnActiveDueTimerWithAManagerConsumesItsCycle()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var metadata = em.System<MetaDataSystem>();
            var system = em.System<SolutionRegenerationSystem>();
            var timing = pair.Server.ResolveDependency<IGameTiming>();
            var beaker = em.SpawnAttachedTo("Beaker", map.GridCoords);
            var missing = em.SpawnAttachedTo(null, map.GridCoords);
#pragma warning disable RA0002 // Configure and inspect the timers without waiting for wall time.
            // Establish the empty-world bound before adding a due timer.
            system.Update(0);
            var dormant = em.AddComponent<SolutionRegenerationComponent>(missing);
            var regen = em.AddComponent<SolutionRegenerationComponent>(beaker);
            regen.SolutionName = "beaker";
            regen.Generated = new Solution("Water", FixedPoint2.New(3));
            regen.Duration = TimeSpan.FromSeconds(5);
            metadata.SetEntityPaused(beaker, true);
            system.Update(0);
            Assert.That(dormant.NextRegenTime, Is.EqualTo(TimeSpan.Zero));
            Assert.That(regen.NextRegenTime, Is.EqualTo(TimeSpan.Zero));
            metadata.SetEntityPaused(beaker, false);
            system.Update(0);
            var next = timing.CurTime + regen.Duration;
            Assert.That(regen.NextRegenTime, Is.EqualTo(next));
            system.Update(0);
            Assert.That(regen.NextRegenTime, Is.EqualTo(next));
#pragma warning restore RA0002
            Assert.That(em.System<SharedSolutionContainerSystem>().TryGetSolution(beaker, "beaker", out _, out var solution), Is.True);
            Assert.That(solution!.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(3)));

            // Once all timers are in the future, a newly started timer must
            // still be processed in this very tick. Zero duration remains due.
            em.DeleteEntity(missing);
            system.Update(0);
            var other = em.SpawnAttachedTo("Beaker", map.GridCoords);
#pragma warning disable RA0002
            var added = em.AddComponent<SolutionRegenerationComponent>(other);
            added.SolutionName = "beaker";
            added.Generated = new Solution("Water", FixedPoint2.New(2));
            added.Duration = TimeSpan.Zero;
#pragma warning restore RA0002
            system.Update(0);
            system.Update(0);
            Assert.That(em.System<SharedSolutionContainerSystem>().TryGetSolution(other, "beaker", out _, out var second), Is.True);
            Assert.That(second!.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(4)));
        });
        await pair.CleanReturnAsync();
    }
}
