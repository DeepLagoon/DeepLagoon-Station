using System.Linq;
using System.Numerics;
using Content.Server._Shitmed.Medical.Surgery;
using Content.Server.Body.Systems;
using Content.Server.Emp;
using Content.Server.Power.Components;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared._Shitmed.Medical.Surgery.Consciousness.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Pain.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Buckle;
using Content.Shared.Damage;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared.Emp;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Tag;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class CyberneticOrganTests
{
    [Test]
    public async Task EmpDisablesCyberneticBenefitsEvenAfterReimplantation()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            var body = entities.System<BodySystem>();
            var torso = body.GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            var heart = Replace("heart", "UpgradedCyberneticHeart");
            var lungs = Replace("lungs", "UpgradedCyberneticLungs");
            var emp = entities.System<EmpSystem>();
            var organExposure = entities.System<DeepLagoonOrganExposureSystem>();

            Assert.That(Functions().StaminaRecoveryBonus, Is.Positive);
            Assert.That(Functions().IndependentLifeSupport, Is.True);
            Assert.That(emp.TryEmpEffects(heart, 0, TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(emp.TryEmpEffects(lungs, 0, TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(Functions().StaminaRecoveryBonus, Is.Zero);
            Assert.That(Functions().IndependentLifeSupport, Is.False);
            Assert.That(Functions().OxygenReserve, Is.Zero);
            Assert.That(organExposure.HasLungFailure(patient), Is.True);

            Assert.That(body.RemoveOrgan(lungs), Is.True);
            Assert.That(body.InsertOrgan(torso, lungs, "lungs"), Is.True);
            Assert.That(entities.GetComponent<OrganComponent>(lungs).Enabled, Is.False);
            Assert.That(organExposure.HasLungFailure(patient), Is.True);

            entities.RemoveComponent<EmpDisabledComponent>(heart);
            entities.RemoveComponent<EmpDisabledComponent>(lungs);
            Assert.That(Functions().StaminaRecoveryBonus, Is.EqualTo(0.15f));
            Assert.That(Functions().IndependentLifeSupport, Is.True);
            Assert.That(Functions().OxygenReserve, Is.Positive);
            Assert.That(organExposure.HasLungFailure(patient), Is.False);

            DeepLagoonOrganFunctionsComponent Functions() => entities.GetComponent<DeepLagoonOrganFunctionsComponent>(patient);

            EntityUid Replace(string slot, string prototype)
            {
                var original = body.GetPartOrgans(torso).Single(organ => organ.Component.SlotId == slot).Id;
                Assert.That(body.RemoveOrgan(original), Is.True);
                var donor = entities.SpawnEntity(prototype, map.GridCoords);
                Assert.That(body.InsertOrgan(torso, donor, slot), Is.True);
                return donor;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OrganPainFollowsTheDamagedOrganThroughReplacement()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            var body = entities.System<BodySystem>();
            var torso = body.GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            var liver = body.GetPartOrgans(torso).Single(organ => organ.Component.SlotId == "liver").Id;
            var replacement = entities.SpawnEntity("BasicCyberneticLiver", map.GridCoords);
            var trauma = entities.System<TraumaSystem>();
            var pain = entities.System<PainSystem>();
            var nerves = entities.System<ConsciousnessSystem>().GetNerveSystem(patient).Value;
            Assert.That(pain.TryAddPainModifier(nerves, torso, "UnrelatedTestPain", 3), Is.True);
            Assert.That(trauma.TrySetOrganDamageModifier(liver, 40, liver, "TestDamage"), Is.True);
            Assert.That(HasOrganPain(), Is.True);

            Assert.That(body.RemoveOrgan(liver), Is.True);
            Assert.That(HasOrganPain(), Is.False);
            Assert.That(body.InsertOrgan(torso, replacement, "liver"), Is.True);
            Assert.That(HasOrganPain(), Is.False);
            Assert.That(pain.TryGetPainModifier(nerves, torso, "UnrelatedTestPain", out _), Is.True);

            Assert.That(body.RemoveOrgan(replacement), Is.True);
            Assert.That(body.InsertOrgan(torso, liver, "liver"), Is.True);
            Assert.That(pain.TryGetPainModifier(nerves, torso, "OrganDamage", out var restored), Is.True);
            Assert.That(restored.Value.Change.Float(), Is.Positive);

            bool HasOrganPain() => pain.TryGetPainModifier(nerves, torso, "OrganDamage", out _);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ImpactAndBlastDamageUseCyberneticResistance()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            var donor = entities.SpawnEntity("BasicCyberneticHeart", map.GridCoords);
            var body = entities.System<BodySystem>();
            var trauma = entities.System<TraumaSystem>();
            var torso = body.GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            foreach (var (id, _) in body.GetPartOrgans(torso).ToArray())
                Assert.That(body.RemoveOrgan(id), Is.True);
            Assert.That(body.InsertOrgan(torso, donor, "heart"), Is.True);
            var organ = entities.GetComponent<OrganComponent>(donor);
            var torsoWounds = entities.GetComponent<WoundableComponent>(torso);

            Assert.That(trauma.TryInflictTrauma((torso, torsoWounds), TraumaSystem.OrganDamage, 20), Is.True);
            var impactLoss = (organ.IntegrityCap - organ.OrganIntegrity).Float();
            Assert.That(impactLoss, Is.EqualTo(125f * 0.03f * 0.65f).Within(0.02f));
            trauma.RestoreOrganIntegrity(donor, organ);

            var damage = new DamageSpecifier();
            damage.DamageDict["Heat"] = 20;
            var explosion = new DeepLagoonExplosionDamageAppliedEvent(damage);
            for (var attempt = 0; attempt < 12 && organ.OrganIntegrity == organ.IntegrityCap; attempt++)
                entities.EventBus.RaiseLocalEvent(patient, ref explosion);
            Assert.That((organ.IntegrityCap - organ.OrganIntegrity).Float(), Is.EqualTo(20f * 0.3f * 0.65f).Within(0.02f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AutodocMovesDonorOutOfStorageAndRepairsInstalledOrgan()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        EntityUid machine = default, surgeon = default, patient = default, donor = default, native = default;

        await pair.Server.WaitAssertion(() =>
        {
            var machineCoords = map.GridCoords.Offset(Vector2.UnitX);
            var surgeonCoords = machineCoords.Offset(Vector2.UnitY);
            var maps = entities.System<SharedMapSystem>();
            maps.SetTile(map.Grid, map.Grid.Comp, machineCoords, map.Tile.Tile);
            maps.SetTile(map.Grid, map.Grid.Comp, surgeonCoords, map.Tile.Tile);
            var table = entities.SpawnEntity("OperatingTable", map.GridCoords);
            machine = entities.SpawnEntity("Autodoc", machineCoords);
            patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            surgeon = entities.SpawnEntity("MobHuman", surgeonCoords);
            donor = entities.SpawnEntity("UpgradedCyberneticHeart", surgeonCoords);
            native = entities.System<BodySystem>().GetBodyOrgans(patient).Single(o => o.Component.SlotId == "heart").Id;
            entities.GetComponent<ApcPowerReceiverComponent>(machine).NeedsPower = false;
            entities.System<TagSystem>().TryAddTag(machine, "InstantDoAfters");
            Assert.That(entities.System<SharedBuckleSystem>().TryBuckle(patient, patient, table), Is.True);
            Assert.That(entities.System<SharedStorageSystem>().Insert(machine, donor, out _), Is.True);
        });

        await pair.Server.WaitRunTicks(30);
        await pair.Server.WaitAssertion(() => Queue(entities.GetComponent<MetaDataComponent>(donor).EntityName));
        await pair.Server.WaitRunTicks(180);

        await pair.Server.WaitAssertion(() =>
        {
            var organs = entities.System<BodySystem>().GetBodyOrgans(patient);
            Assert.That(organs.Single(o => o.Component.SlotId == "heart").Id, Is.EqualTo(donor));
            var storage = entities.GetComponent<StorageComponent>(machine).Container;
            Assert.That(storage.ContainedEntities, Does.Contain(native).And.Not.Contain(donor));
            Assert.That(entities.GetComponent<OrganComponent>(native).Body, Is.Null);
            Assert.That(entities.System<TraumaSystem>().TrySetOrganDamageModifier(donor, 30, donor, "test"), Is.True);
            var surgery = entities.System<SurgerySystem>().GetSingleton("DLSurgeryRepairCyberneticOrgans").Value;
            Queue(entities.GetComponent<MetaDataComponent>(surgery).EntityName);
        });

        await pair.Server.WaitRunTicks(180);
        await pair.Server.WaitAssertion(() =>
        {
            var organ = entities.GetComponent<OrganComponent>(donor);
            Assert.That(organ.Body, Is.EqualTo(patient));
            // The queued operation also includes incision steps that can cause separate trauma.
            // The injected damage must be removed independently of those injuries.
            Assert.That(organ.IntegrityModifiers.ContainsKey(("test", donor)), Is.False);
            Assert.That(organ.OrganIntegrity, Is.GreaterThan(organ.IntegrityCap - 30));
            Assert.That(entities.GetComponent<StorageComponent>(machine).Container.ContainedEntities.Count(e => e == native),
                Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();

        void Queue(string label)
        {
            var key = DeepLagoonAutodocUiKey.Key;
            var machineNet = entities.GetNetEntity(machine);
            var refresh = new DeepLagoonAutodocRefreshMessage { Actor = surgeon, Entity = machineNet, UiKey = key };
            entities.EventBus.RaiseLocalEvent(machine, refresh);
            var ui = entities.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetUiState<DeepLagoonAutodocUiState>(machine, key, out var state), Is.True);
            Assert.That(state.Ready, Is.True);
            var index = Array.FindIndex(state.Choices, choice => choice.Contains(label, StringComparison.Ordinal));
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            var run = new DeepLagoonAutodocRunMessage(state.Revision, [index]) { Actor = surgeon, Entity = machineNet, UiKey = key };
            entities.EventBus.RaiseLocalEvent(machine, run);
        }
    }

    [TestCase("MobHuman", "BasicCyberneticHeart", "heart")]
    [TestCase("MobAriral", "UpgradedCyberneticHeart", "heart")]
    [TestCase("MobVulpkanin", "BasicCyberneticLiver", "liver")]
    [TestCase("MobSlimePerson", "BasicCyberneticLungs", "lungs")]
    [TestCase("MobHuman", "UpgradedCyberneticLungs", "lungs")]
    public async Task TransplantAndRepair(string patientId, string organId, string slot)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var patient = entities.SpawnEntity(patientId, map.GridCoords);
            var donor = entities.SpawnEntity(organId, map.GridCoords);
            var body = entities.System<BodySystem>();
            var trauma = entities.System<TraumaSystem>();
            var surgery = entities.System<SurgerySystem>();
            var torso = body.GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            var native = body.GetPartOrgans(torso).Single(o => o.Component.SlotId == slot).Id;
            var organ = entities.GetComponent<OrganComponent>(donor);
            var repair = surgery.GetSingleton("DLSurgeryRepairCyberneticOrgans").Value;
            var organicTreatment = surgery.GetSingleton("DLSurgeryHealOrgans").Value;

            Assert.That(body.InsertOrgan(torso, donor, slot == "heart" ? "lungs" : "heart"), Is.False);
            Assert.That(body.RemoveOrgan(native), Is.True);
            Assert.That(body.InsertOrgan(torso, donor, slot), Is.True);
            Assert.That(body.InsertOrgan(torso, donor, slot), Is.False);
            Assert.That(organ.Body, Is.EqualTo(patient));
            Assert.That(entities.System<DeepLagoonNerveEffectsSystem>().IsOrganicOrgan(donor), Is.False);
            Assert.That(Offered(repair), Is.False);

            Assert.That(trauma.TrySetOrganDamageModifier(donor, 4, donor, "test"), Is.True);
            var damaged = organ.OrganIntegrity;
            trauma.HealMinorOrganDamage(donor, organ);
            Assert.That(organ.OrganIntegrity, Is.EqualTo(damaged));
            Assert.That(Offered(repair), Is.True);
            Assert.That(Offered(organicTreatment), Is.False);

            var screwdriver = entities.SpawnEntity("Screwdriver", map.GridCoords);
            var cable = entities.SpawnEntity("CableApcStack", map.GridCoords);
            var stack = entities.GetComponent<StackComponent>(cable);
            var amount = stack.Count;
            var step = surgery.GetSingleton("DLSurgeryStepRepairCyberneticOrgans").Value;
            var finished = new SurgeryStepEvent(patient, patient, torso, [screwdriver, cable], repair);
            entities.EventBus.RaiseLocalEvent(step, ref finished);
            Assert.That(organ.OrganIntegrity, Is.EqualTo(organ.IntegrityCap));
            Assert.That(stack.Count, Is.EqualTo(amount - 1));
            Assert.That(Offered(repair), Is.False);

            for (var i = 0; i < 3; i++)
            {
                Assert.That(body.RemoveOrgan(donor), Is.True);
                Assert.That(organ.Body, Is.Null);
                Assert.That(StaminaBonus(), Is.Zero);
                Assert.That(HasIndependentLifeSupport(), Is.False);
                Assert.That(body.InsertOrgan(torso, donor, slot), Is.True);
                Assert.That(body.GetPartOrgans(torso).Count(o => o.Component.SlotId == slot), Is.EqualTo(1));
                Assert.That(StaminaBonus(), Is.EqualTo(organId == "UpgradedCyberneticHeart" ? 0.15f : 0f));
                Assert.That(HasIndependentLifeSupport(), Is.EqualTo(organId == "UpgradedCyberneticLungs"));
            }

            Assert.That(trauma.TrySetOrganDamageModifier(donor, organ.IntegrityCap, donor, "test"), Is.True);
            Assert.That(organ.OrganIntegrity.Float(), Is.Zero);
            Assert.That(StaminaBonus(), Is.Zero);
            Assert.That(HasIndependentLifeSupport(), Is.False);
            var exposure = entities.System<DeepLagoonOrganExposureSystem>();
            Assert.That(exposure.HasLungFailure(patient), Is.EqualTo(slot == "lungs"));
            var mobState = entities.System<MobStateSystem>();
            Assert.That(mobState.IsDead(patient), Is.EqualTo(slot == "heart"));
            if (slot == "heart")
            {
                mobState.ChangeMobState(patient, MobState.Alive);
                Assert.That(mobState.IsDead(patient), Is.True);
            }
            Assert.That(Offered(repair), Is.True);
            entities.EventBus.RaiseLocalEvent(step, ref finished);
            Assert.That(organ.OrganIntegrity, Is.EqualTo(organ.IntegrityCap));
            Assert.That(exposure.HasFatalOrganFailure(patient), Is.False);
            if (slot == "heart")
            {
                mobState.ChangeMobState(patient, MobState.Alive);
                Assert.That(mobState.IsDead(patient), Is.False);
                Assert.That(StaminaBonus(), Is.EqualTo(organId == "UpgradedCyberneticHeart" ? 0.15f : 0f));
            }

            entities.DeleteEntity(native);
            entities.DeleteEntity(screwdriver);
            entities.DeleteEntity(cable);
            entities.DeleteEntity(patient);

            bool Offered(EntityUid operation)
            {
                var valid = new SurgeryValidEvent(patient, torso);
                entities.EventBus.RaiseLocalEvent(operation, ref valid);
                return !valid.Cancelled;
            }

            float StaminaBonus() =>
                entities.TryGetComponent<DeepLagoonOrganFunctionsComponent>(patient, out var functions)
                    ? functions.StaminaRecoveryBonus : 0f;

            bool HasIndependentLifeSupport() =>
                entities.TryGetComponent<DeepLagoonOrganFunctionsComponent>(patient, out var functions)
                && functions.IndependentLifeSupport;
        });
        await pair.CleanReturnAsync();
    }
}
