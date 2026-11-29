using System;
using System.Linq;
using Content.Server._DeepLagoon.Exchange;
using Content.Server.Power.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class CryptoConverterRuntimeTests
{
    [Test]
    public async Task ConverterPrototypeLoadsAndWalletGrantAndCooldownSurviveSerialization()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var uid = e.SpawnEntity("ComputerGoidaTelecrystalConverter", MapCoordinates.Nullspace);
            var comp = e.GetComponent<CryptoConverterComponent>(uid);
            comp.User = Guid.NewGuid(); comp.Slot = 3; comp.Profile = 123;
            comp.Address = "ABC123"; comp.WalletVersion = Guid.NewGuid(); comp.NextAt = 1234567890; comp.Produced = 15;
            var serialization = pair.Server.ResolveDependency<ISerializationManager>();
            var restored = serialization.Read<CryptoConverterComponent>(serialization.WriteValue(comp, alwaysWrite: true));
            Assert.That((restored.User, restored.Slot, restored.Profile, restored.Address, restored.WalletVersion, restored.NextAt, restored.Produced),
                Is.EqualTo((comp.User, comp.Slot, comp.Profile, comp.Address, comp.WalletVersion, comp.NextAt, comp.Produced)));
            Assert.That(e.HasComponent<ApcPowerReceiverComponent>(uid), Is.True);
            var crystal = e.SpawnEntity("Telecrystal1", MapCoordinates.Nullspace);
            Assert.That(e.GetComponent<Content.Shared.Stacks.StackComponent>(crystal).Count, Is.EqualTo(1));
            e.DeleteEntity(crystal);
            e.System<CryptoConverterSystem>().Update(1);
            Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == "Telecrystal1"), Is.Zero,
                "An unpowered computer must not create a reward or start payment.");
            Assert.That(comp.Busy, Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
