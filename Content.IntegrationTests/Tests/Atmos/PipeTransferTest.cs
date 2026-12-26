#nullable enable
using System.Collections.Generic;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Atmos.Piping.Binary.Components;
using Content.Server.Atmos.Piping.Components;
using Content.Server.Atmos.Piping.Trinary.Components;
using Content.Server.NodeContainer.NodeGroups;
using Content.Server.Power.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.NodeContainer;
using Content.Shared.NodeContainer.NodeGroups;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Atmos;

[TestFixture]
public sealed class PipeTransferTest
{
    private static GasMixture Pipe(float moles = 0, float temperature = 293)
    {
        var air = new GasMixture(200) { Temperature = temperature };
        air.SetMoles(Gas.Oxygen, moles);
        return air;
    }

    [Test]
    public async Task PumpAndFilterLoop()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var atmos = entities.System<AtmosphereSystem>();

        await server.WaitAssertion(() =>
        {
            var pump = entities.Spawn("GasPressurePump");
            var first = entities.Spawn("GasFilter");
            var second = entities.Spawn("GasFilter");
            var volume = entities.Spawn("GasVolumePump");
            entities.RemoveComponent<ApcPowerReceiverComponent>(pump);
            entities.RemoveComponent<ApcPowerReceiverComponent>(volume);
            var pressurePump = entities.GetComponent<GasPressurePumpComponent>(pump);
            pressurePump.Enabled = true;
            pressurePump.TargetPressure = 4499.9f;
            var volumePump = entities.GetComponent<GasVolumePumpComponent>(volume);
            volumePump.Enabled = true;
            foreach (var filter in new[] { first, second })
            {
                var comp = entities.GetComponent<GasFilterComponent>(filter);
                comp.Enabled = true;
                comp.FilterGases.Clear();
            }

            var batch = new PipeTransferBatch();
            var ev = new AtmosDeviceUpdateEvent(1f, null, null);
            var saved = new Dictionary<Node, INodeGroup?>();
            void Connect(EntityUid uid, string port, GasMixture gas)
            {
                var node = entities.GetComponent<NodeContainerComponent>(uid).Nodes[port];
                saved.TryAdd(node, node.NodeGroup);
                node.NodeGroup = new PipeNet { Air = gas };
            }

            void Tick(params EntityUid[] order)
            {
                using var scope = atmos.BeginPipeTransfers(batch);
                foreach (var uid in order)
                    entities.EventBus.RaiseLocalEvent(uid, ref ev);
                batch.Commit(atmos);
            }

            try
            {
                var source = Pipe(10000);
                var a = Pipe();
                var b = Pipe();
                var side = Pipe();
                Connect(pump, "inlet", source);
                Connect(pump, "outlet", a);
                Connect(first, "inlet", a);
                Connect(first, "outlet", b);
                Connect(first, "filter", side);
                Connect(second, "inlet", b);
                Connect(second, "outlet", a);
                Connect(second, "filter", Pipe());
                foreach (var order in new[]
                         {
                             new[] { pump, second, first }, new[] { pump, first, second },
                             new[] { first, second, pump }, new[] { second, first, pump },
                             new[] { first, pump, second }, new[] { second, pump, first },
                         })
                {
                    source.SetMoles(Gas.Oxygen, 10000);
                    a.Clear();
                    b.Clear();
                    Tick(order);
                    Assert.That(a.Pressure, Is.EqualTo(4499.9f).Within(0.01f));
                    Assert.That(b.TotalMoles, Is.Zero);
                    Tick(order);
                    Assert.That(b.TotalMoles, Is.Positive);
                    for (var i = 0; i < 40; i++)
                    {
                        Tick(order);
                        Assert.That(a.Pressure, Is.LessThanOrEqualTo(4500f));
                        Assert.That(b.Pressure, Is.LessThanOrEqualTo(4500f));
                        Assert.That(source.TotalMoles + a.TotalMoles + b.TotalMoles, Is.EqualTo(10000).Within(0.02));
                    }
                }

                // Both ports of a multigas filter must return overflow to the inlet.
                a.SetMoles(Gas.Oxygen, 2000);
                a.SetMoles(Gas.Nitrogen, 2000);
                b.Clear();
                entities.GetComponent<GasFilterComponent>(first).FilterGases.Add(Gas.Nitrogen);
                Tick(first);
                Assert.That(b.Pressure, Is.InRange(4499.9f, 4500f));
                Assert.That(side.Pressure, Is.InRange(4499.9f, 4500f));
                Assert.That(a.GetMoles(Gas.Nitrogen) + side.GetMoles(Gas.Nitrogen), Is.EqualTo(2000).Within(0.001));
                Assert.That(a.GetMoles(Gas.Oxygen) + b.GetMoles(Gas.Oxygen), Is.EqualTo(2000).Within(0.001));

                Connect(volume, "inlet", source);
                Connect(volume, "outlet", b);
                Tick(volume);
                Assert.That(b.Pressure, Is.InRange(8999.9f, 9000f));
                volumePump.Overclocked = true;
                volumePump.LeakRatio = 0;
                Tick(volume);
                Assert.That(b.Pressure, Is.GreaterThan(9000f));
            }
            finally
            {
                foreach (var (node, group) in saved)
                    node.NodeGroup = group;
                foreach (var uid in new[] { pump, first, second, volume })
                    entities.DeleteEntity(uid);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SharedOutputAcrossFrames()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var atmos = server.EntMan.System<AtmosphereSystem>();
        await server.WaitAssertion(() =>
        {
            var batch = new PipeTransferBatch();
            var pipe = Pipe(100);
            var canister = Pipe();
            canister.SetMoles(Gas.Nitrogen, 40);
            using (atmos.BeginPipeTransfers(batch))
                atmos.ExchangePipeGas(pipe, canister);

            Assert.That(pipe.TotalMoles, Is.EqualTo(50));
            Assert.That(pipe.GetMoles(Gas.Nitrogen), Is.Zero);
            batch.Commit(atmos);
            Assert.That(pipe.GetMoles(Gas.Nitrogen), Is.EqualTo(20));
            Assert.That(canister.TotalMoles, Is.EqualTo(70));

            var cold = Pipe(100, 100);
            var hot = Pipe(0, 900);
            hot.SetMoles(Gas.Plasma, 1000);
            var outlet = Pipe();
            using (atmos.BeginPipeTransfers(batch))
                atmos.TransferPipeGas(cold, outlet, cold.RemoveRatio(1), 4500);

            Assert.That(outlet.TotalMoles, Is.Zero);
            using (atmos.BeginPipeTransfers(batch))
                atmos.TransferPipeGas(hot, outlet, hot.RemoveRatio(1), 4500);

            Assert.That(outlet.TotalMoles, Is.Zero);
            batch.Commit(atmos);
            Assert.That(outlet.Pressure, Is.InRange(4499.9f, 4500f));
            Assert.That(outlet.TotalMoles + hot.TotalMoles, Is.EqualTo(1100).Within(0.001));

            using (atmos.BeginPipeTransfers(batch))
                atmos.QueuePipeGas(outlet, hot.Remove(10));

            var left = Pipe();
            var right = Pipe();
            batch.Redistribute(atmos, outlet, [left, right]);
            Assert.That(left.TotalMoles, Is.Zero);
            batch.Commit(atmos);
            Assert.That(left.TotalMoles, Is.EqualTo(5).Within(0.001));
            Assert.That(right.TotalMoles, Is.EqualTo(5).Within(0.001));
        });

        await pair.CleanReturnAsync();
    }
}
