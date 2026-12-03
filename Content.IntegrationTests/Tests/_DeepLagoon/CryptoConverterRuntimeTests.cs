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
    [TestCase("ComputerGoidaTelecrystalConverter", "goida", "Telecrystal1")]
    [TestCase("ComputerContribTelecrystalConverter", "contrib", "FederationMilitaryCredit1")]
    [TestCase("ComputerIdeasTelecrystalConverter", "ideas", "MMCIndustrialCredit1")]
    public async Task ConverterPrototypeLoadsAndWalletGrantAndCooldownSurviveSerialization(string prototype, string asset, string reward)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var uid = e.SpawnEntity(prototype, MapCoordinates.Nullspace);
            var comp = e.GetComponent<CryptoConverterComponent>(uid);
            Assert.That(comp.Asset, Is.EqualTo(asset));
            Assert.That(comp.RewardPrototype, Is.EqualTo(reward));
            comp.User = Guid.NewGuid(); comp.Slot = 3; comp.Profile = 123;
            comp.Address = "ABC123"; comp.WalletVersion = Guid.NewGuid(); comp.NextAt = 1234567890; comp.Produced = 15;
            var serialization = pair.Server.ResolveDependency<ISerializationManager>();
            var restored = serialization.Read<CryptoConverterComponent>(serialization.WriteValue(comp, alwaysWrite: true));
            Assert.That((restored.User, restored.Slot, restored.Profile, restored.Address, restored.WalletVersion, restored.NextAt, restored.Produced),
                Is.EqualTo((comp.User, comp.Slot, comp.Profile, comp.Address, comp.WalletVersion, comp.NextAt, comp.Produced)));
            Assert.That((restored.Asset, restored.RewardPrototype, restored.Accent), Is.EqualTo((asset, reward, comp.Accent)));
            Assert.That(e.HasComponent<ApcPowerReceiverComponent>(uid), Is.True);
            var crystal = e.SpawnEntity(reward, MapCoordinates.Nullspace);
            Assert.That(e.GetComponent<Content.Shared.Stacks.StackComponent>(crystal).Count, Is.EqualTo(1));
            e.System<Content.Shared.Stacks.SharedStackSystem>().SetCount(crystal, 17);
            Assert.That(e.GetComponent<Content.Shared.Stacks.StackComponent>(crystal).Count, Is.EqualTo(17));
            e.DeleteEntity(crystal);
            e.System<CryptoConverterSystem>().Update(1);
            Assert.That(e.EntityQuery<MetaDataComponent>().Count(m => m.EntityPrototype?.ID == reward), Is.Zero,
                "An unpowered computer must not create a reward or start payment.");
            Assert.That(comp.Busy, Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
