using System.Linq;
using System.Numerics;
using Content.Server.Administration.Systems;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Body.Systems;
using Content.Server.EntityEffects.Effects;
using Content.Server.Lathe;
using Content.Server.Medical;
using Content.Server.Power.Components;
using Content.Server.Vampiric;
using Content.Server._Shitmed.Medical.Surgery;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Steps.Parts;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Armor;
using Content.Shared.Atmos;
using Content.Shared.Body.Part;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.EntityEffects;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Content.Shared.Materials;
using Content.Shared.MedicalScanner;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Research.Prototypes;
using Content.Shared.Tag;
using Robust.Shared.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class AnatomyFollowupTests
{
    [TestPrototypes]
    private const string ArmorPrototypes = """
        - type: entity
          id: TestAnatomyHelmet
          parent: ClothingHeadBase
          components:
          - type: Armor
            coverage: Head
            coveredExplosionCoefficient: 0.4
            modifiers:
              coefficients:
                Blunt: 0.5
        """;

    [Test]
    public async Task OpenIncisionsSlowMovementUntilClosedOrDetached()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            var body = entities.System<BodySystem>();
            var torso = body.GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            var arm = body.GetBodyChildrenOfType(patient, BodyPartType.Arm, symmetry: BodyPartSymmetry.Right).Single().Id;
            var hand = body.GetBodyChildrenOfType(patient, BodyPartType.Hand, symmetry: BodyPartSymmetry.Right).Single().Id;
            var speed = entities.GetComponent<MovementSpeedModifierComponent>(patient);
            var walk = speed.WalkSpeedModifier;
            var sprint = speed.SprintSpeedModifier;

            entities.AddComponent<IncisionOpenComponent>(torso);
            Assert.That(speed.WalkSpeedModifier, Is.EqualTo(walk * 0.95f).Within(0.001f));
            entities.AddComponent<IncisionOpenComponent>(hand);
            Assert.That(speed.WalkSpeedModifier, Is.EqualTo(walk * 0.90f).Within(0.001f));
            Assert.That(speed.SprintSpeedModifier, Is.EqualTo(sprint * 0.90f).Within(0.001f));

            var incisions = entities.GetComponent<DeepLagoonOpenIncisionsComponent>(patient);
            var transform = entities.GetComponent<TransformComponent>(patient);
            var coordinates = transform.Coordinates;
            var move = new MoveEvent((patient, transform, entities.GetComponent<MetaDataComponent>(patient)),
                coordinates, coordinates.Offset(Vector2.UnitX / 4), transform.LocalRotation, transform.LocalRotation);
            entities.EventBus.RaiseLocalEvent(patient, ref move);
            Assert.That(incisions.NextWarning, Is.EqualTo(TimeSpan.Zero));

            var mover = entities.GetComponent<InputMoverComponent>(patient);
            mover.HeldMoveButtons = MoveButtons.Right;
            entities.EventBus.RaiseLocalEvent(patient, ref move);
            var nextWarning = incisions.NextWarning;
            Assert.That(nextWarning, Is.GreaterThan(pair.Server.Timing.CurTime));
            entities.EventBus.RaiseLocalEvent(patient, ref move);
            Assert.That(incisions.NextWarning, Is.EqualTo(nextWarning));
            mover.HeldMoveButtons = MoveButtons.None;

            var (parent, slot) = body.GetParentPartAndSlotOrNull(arm).Value;
            var (handParent, handSlot) = body.GetParentPartAndSlotOrNull(hand).Value;
            Assert.That(body.DetachPart(parent, slot, arm), Is.True);
            Assert.That(speed.WalkSpeedModifier, Is.EqualTo(walk * 0.95f).Within(0.001f));
            Assert.That(body.AttachPart(parent, slot, arm), Is.True);
            Assert.That(speed.WalkSpeedModifier, Is.EqualTo(walk * 0.95f).Within(0.001f));
            Assert.That(body.AttachPart(handParent, handSlot, hand), Is.True);
            Assert.That(speed.WalkSpeedModifier, Is.EqualTo(walk * 0.90f).Within(0.001f));

            entities.RemoveComponent<IncisionOpenComponent>(hand);
            Assert.That(speed.WalkSpeedModifier, Is.EqualTo(walk * 0.95f).Within(0.001f));
            entities.RemoveComponent<IncisionOpenComponent>(torso);
            Assert.That(entities.HasComponent<DeepLagoonOpenIncisionsComponent>(patient), Is.False);
            Assert.That(speed.WalkSpeedModifier, Is.EqualTo(walk).Within(0.001f));
            Assert.That(speed.SprintSpeedModifier, Is.EqualTo(sprint).Within(0.001f));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("MobHuman")]
    [TestCase("MobIPC")]
    [TestCase("MobSynth")]
    [TestCase("MobResomi")]
    [TestCase("MobFeroxi")]
    [TestCase("MobHuman", "SpeedRightLeg")]
    public async Task LocalIntegrityRecoversThroughHealingAndRejuvenate(string prototype, string? replacement = null)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var patient = entities.SpawnEntity(prototype, map.GridCoords);
            var body = entities.System<BodySystem>();
            var arm = body.GetBodyChildrenOfType(patient, BodyPartType.Arm).First().Id;
            if (replacement != null)
            {
                var leg = body.GetBodyChildrenOfType(patient, BodyPartType.Leg, symmetry: BodyPartSymmetry.Right).Single().Id;
                var (parent, slot) = body.GetParentPartAndSlotOrNull(leg).Value;
                var donor = entities.SpawnEntity(replacement, map.GridCoords);
                Assert.That(body.DetachPart(parent, slot, leg), Is.True);
                Assert.That(body.AttachPart(parent, slot, donor), Is.True);
                arm = donor;
            }
            var wounds = entities.System<WoundSystem>();
            var damage = entities.System<DamageableSystem>();
            Assert.That(wounds.TryGetPartIntegrity(arm, out var healthy, out var maximum), Is.True);
            Assert.That(healthy, Is.EqualTo(maximum));

            var delta = new DamageSpecifier();
            delta.DamageDict["Blunt"] = 3;
            damage.TryChangeDamage(arm, delta, ignoreResistances: true, canSever: false);
            Assert.That(wounds.TryGetPartIntegrity(arm, out var injured, out _), Is.True);
            Assert.That(injured.Float(), Is.LessThan(healthy.Float()));

            damage.TryChangeDamage(arm, delta * -1, ignoreResistances: true, canSever: false);
            Assert.That(wounds.TryGetPartIntegrity(arm, out var healed, out _), Is.True);
            Assert.That(healed, Is.EqualTo(healthy));

            damage.TryChangeDamage(arm, delta, ignoreResistances: true, canSever: false);
            foreach (var (part, _) in body.GetBodyChildren(patient).ToArray())
                damage.TryChangeDamage(part, delta, ignoreResistances: true, canSever: false,
                    originFlag: DamageableSystem.DamageOriginFlag.Chemical);
            entities.System<RejuvenateSystem>().PerformRejuvenate(patient);
            Assert.That(wounds.TryGetPartIntegrity(arm, out healed, out _), Is.True);
            Assert.That(healed, Is.EqualTo(healthy));
            foreach (var (part, _) in body.GetBodyChildren(patient))
                if (wounds.TryGetPartIntegrity(part, out var current, out var limit))
                    Assert.That(current, Is.EqualTo(limit), part.ToString());
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Medicine")]
    [TestCase("Bandage")]
    [TestCase("Surgery")]
    [TestCase("Rejuvenate")]
    public async Task ResidualWoundIsDiagnosedAndTreatedAtZeroGeneralDamage(string treatment)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var patient = entities.SpawnEntity("MobResomi", map.GridCoords);
            var torso = entities.System<BodySystem>().GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            var damage = entities.System<DamageableSystem>();
            var wounds = entities.System<WoundSystem>();
            var hit = new DamageSpecifier();
            hit.DamageDict["Blunt"] = FixedPoint2.New(57.6f);
            damage.TryChangeDamage(torso, hit, ignoreResistances: true, canSever: false,
                originFlag: DamageableSystem.DamageOriginFlag.Chemical);
            damage.SetAllDamage(patient, entities.GetComponent<DamageableComponent>(patient), 0);

            Assert.That(entities.GetComponent<DamageableComponent>(patient).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<DamageableComponent>(torso).TotalDamage.Float(), Is.Zero);
            Assert.That(wounds.TryGetPartIntegrity(torso, out var current, out var maximum), Is.True);
            Assert.That(maximum.Float(), Is.EqualTo(600));
            Assert.That(current.Float(), Is.EqualTo(542.4f).Within(0.03f));
            var analyzer = entities.System<HealthAnalyzerSystem>();
            var scan = new HealthAnalyzerScannedUserMessage(entities.GetNetEntity(patient), 0, 1,
                true, false, false, false, null, entities.GetNetEntity(torso));
            analyzer.PopulateDiagnostics(patient, torso, scan);
            Assert.That(scan.TraumaDiagnostics.Skip(1).Any(line => line.Contains(FixedPoint2.New(57.6f).ToString())), Is.True);

            switch (treatment)
            {
                case "Medicine":
                    new HealthChange { Damage = hit * -2f }.Effect(new EntityEffectReagentArgs(
                        patient, entities, null, null, 1, null, null, 1));
                    break;
                case "Bandage":
                    entities.System<TagSystem>().TryAddTag(patient, "InstantDoAfters");
                    var bandage = entities.SpawnEntity("MedicatedSuture", map.GridCoords);
                    Assert.That(entities.System<SharedHandsSystem>().TryPickupAnyHand(patient, bandage), Is.True);
                    for (var i = 0; i < 10 && current < maximum; i++)
                    {
                        var use = new UseInHandEvent(patient);
                        entities.EventBus.RaiseLocalEvent(bandage, use);
                        Assert.That(use.Handled, Is.True);
                        wounds.TryGetPartIntegrity(torso, out current, out _);
                    }
                    break;
                case "Surgery":
                    var surgery = entities.System<SurgerySystem>();
                    const string stepId = "DeepLagoonSurgeryStepRepairTissues";
                    var operation = surgery.GetSingleton("DeepLagoonSurgeryTendWounds").Value;
                    var step = surgery.GetSingleton(stepId).Value;
                    var machine = entities.SpawnEntity("Autodoc", map.GridCoords);
                    Assert.That(surgery.IsStepComplete(patient, torso, stepId, operation), Is.False);
                    for (var i = 0; i < 20 && !surgery.IsStepComplete(patient, torso, stepId, operation); i++)
                    {
                        var repair = new SurgeryStepEvent(machine, patient, torso, [machine], operation);
                        entities.EventBus.RaiseLocalEvent(step, ref repair);
                    }
                    Assert.That(surgery.IsStepComplete(patient, torso, stepId, operation), Is.True);
                    break;
                case "Rejuvenate":
                    entities.System<RejuvenateSystem>().PerformRejuvenate(patient);
                    break;
            }

            Assert.That(wounds.TryGetPartIntegrity(torso, out current, out _), Is.True);
            Assert.That(current, Is.EqualTo(maximum));
            var after = new HealthAnalyzerScannedUserMessage(entities.GetNetEntity(patient), 0, 1,
                true, false, false, false, null, entities.GetNetEntity(torso));
            analyzer.PopulateDiagnostics(patient, torso, after);
            Assert.That(after.TraumaDiagnostics, Has.Count.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NaturalHealingRepairsAResidualWoundAtZeroGeneralDamage()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var entities = pair.Server.EntMan;
        var map = EntityUid.Invalid;
        var torso = EntityUid.Invalid;
        await pair.Server.WaitAssertion(() =>
        {
            map = entities.System<SharedMapSystem>().CreateMap(out var mapId);
            var air = new float[Atmospherics.AdjustedNumberOfGases];
            air[(int) Gas.Oxygen] = 21.82f;
            air[(int) Gas.Nitrogen] = 82.10f;
            entities.System<AtmosphereSystem>().SetMapAtmosphere(map, false, new GasMixture(air, Atmospherics.T20C));
            var patient = entities.SpawnEntity("MobResomi", new MapCoordinates(0, 0, mapId));
            torso = entities.System<BodySystem>().GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            var damage = entities.System<DamageableSystem>();
            var hit = new DamageSpecifier();
            hit.DamageDict["Blunt"] = FixedPoint2.New(0.06f);
            damage.TryChangeDamage(torso, hit, ignoreResistances: true, canSever: false);
            damage.SetAllDamage(patient, entities.GetComponent<DamageableComponent>(patient), 0);
            Assert.That(entities.System<WoundSystem>().TryGetPartIntegrity(torso, out var current, out var maximum), Is.True);
            Assert.That(current, Is.LessThan(maximum));
        });

        await pair.Server.WaitRunTicks(pair.Server.Timing.TickRate * 10);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.System<WoundSystem>().TryGetPartIntegrity(torso, out var current, out var maximum), Is.True);
            Assert.That(current, Is.EqualTo(maximum));
            entities.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Oculine", "eyes")]
    [TestCase("Mannitol", "brain")]
    public async Task MedicineRepairsOnlyTheIntendedOrganAndScalesWithDose(string reagent, string slot)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            var organs = entities.System<BodySystem>().GetBodyOrgans(patient).ToArray();
            var (target, organ) = organs.Single(organ => organ.Component.SlotId == slot);
            var (liverId, liver) = organs.Single(organ => organ.Component.SlotId == "liver");
            var trauma = entities.System<TraumaSystem>();
            var proto = pair.Server.ResolveDependency<IPrototypeManager>().Index<ReagentPrototype>(reagent);
            var effect = proto.Metabolisms!["Medicine"].Effects.OfType<HealOrganIntegrity>().Single();
            trauma.TrySetOrganDamageModifier(target, 20, target, "test");
            trauma.TrySetOrganDamageModifier(liverId, 20, liverId, "test");
            var before = organ.OrganIntegrity;
            var liverBefore = liver.OrganIntegrity;

            effect.Effect(new EntityEffectReagentArgs(patient, entities, null, null, 1, proto, null, 1));
            Assert.That((organ.OrganIntegrity - before).Float(), Is.EqualTo(2.5f));
            Assert.That(organ.OrganIntegrity.Float(), Is.LessThan(organ.IntegrityCap.Float()));
            Assert.That(liver.OrganIntegrity, Is.EqualTo(liverBefore));
            for (var dose = 0; dose < 7; dose++)
                effect.Effect(new EntityEffectReagentArgs(patient, entities, null, null, 1, proto, null, 1));
            Assert.That(organ.OrganIntegrity, Is.EqualTo(organ.IntegrityCap));
            Assert.That(entities.HasComponent<DeepLagoonOrganFunctionsComponent>(patient), Is.False);

            if (slot == "eyes")
            {
                var body = entities.System<BodySystem>();
                var head = body.GetBodyChildrenOfType(patient, BodyPartType.Head).Single().Id;
                var cyberneticEyes = entities.SpawnEntity("BasicCyberneticEyes", map.GridCoords);
                Assert.That(body.RemoveOrgan(target), Is.True);
                Assert.That(body.InsertOrgan(head, cyberneticEyes, "eyes"), Is.True);
                trauma.TrySetOrganDamageModifier(cyberneticEyes, 10, cyberneticEyes, "test");
                var cybernetic = entities.GetComponent<Content.Shared.Body.Organ.OrganComponent>(cyberneticEyes);
                var damaged = cybernetic.OrganIntegrity;
                effect.Effect(new EntityEffectReagentArgs(patient, entities, null, null, 5, proto, null, 1));
                Assert.That(cybernetic.OrganIntegrity, Is.EqualTo(damaged));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LocalArmorUsesExistingCoefficientExactlyOnce()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var armored = entities.SpawnEntity("MobHuman", map.GridCoords);
            var unarmored = entities.SpawnEntity("MobHuman", map.GridCoords);
            var helmet = entities.SpawnEntity("TestAnatomyHelmet", map.GridCoords);
            Assert.That(entities.System<InventorySystem>().TryEquip(armored, helmet, "head", force: true), Is.True);

            var armoredHead = Strike(armored, BodyPartType.Head, BodyPartSymmetry.None, TargetBodyPart.Head);
            var unarmoredHead = Strike(unarmored, BodyPartType.Head, BodyPartSymmetry.None, TargetBodyPart.Head);
            Assert.That(armoredHead.Local, Is.EqualTo(unarmoredHead.Local * 0.5f).Within(0.02f));
            Assert.That(armoredHead.Body, Is.EqualTo(unarmoredHead.Body * 0.5f).Within(0.02f));

            var armoredLeg = Strike(armored, BodyPartType.Leg, BodyPartSymmetry.Left, TargetBodyPart.LeftLeg);
            var unarmoredLeg = Strike(unarmored, BodyPartType.Leg, BodyPartSymmetry.Left, TargetBodyPart.LeftLeg);
            Assert.That(armoredLeg.Local, Is.EqualTo(unarmoredLeg.Local).Within(0.02f));
            Assert.That(armoredLeg.Body, Is.EqualTo(unarmoredLeg.Body).Within(0.02f));

            var protection = entities.System<SharedArmorSystem>().GetAnatomicalBlastScales(armored)!;
            const float average = (0.4f + 5f) / 6f;
            Assert.That(protection[TargetBodyPart.Head] * average, Is.EqualTo(0.4f).Within(0.0001f));
            Assert.That(protection[TargetBodyPart.LeftLeg] * average, Is.EqualTo(1f).Within(0.0001f));

            (float Local, float Body) Strike(EntityUid patient, BodyPartType type, BodyPartSymmetry side, TargetBodyPart target)
            {
                var limb = entities.System<BodySystem>().GetBodyChildrenOfType(patient, type, symmetry: side).Single().Id;
                var wounds = entities.System<WoundSystem>();
                wounds.TryGetPartIntegrity(limb, out var before, out _);
                var hit = new DamageSpecifier();
                hit.DamageDict["Blunt"] = 8;
                var delta = entities.System<DamageableSystem>().TryChangeDamage(patient, hit, canSever: false, targetPart: target);
                wounds.TryGetPartIntegrity(limb, out var after, out _);
                return ((before - after).Float(), delta!.GetTotal().Float());
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("MedicalStitches")]
    [TestCase("OmnimedTool")]
    public async Task VesselRepairUsesEitherAdvertisedTool(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();

            var patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            var tool = entities.SpawnEntity(prototype, map.GridCoords);
            Assert.That(entities.System<SharedHandsSystem>().TryPickupAnyHand(patient, tool), Is.True);
            var torso = entities.System<BodySystem>().GetBodyChildrenOfType(patient, BodyPartType.Torso).Single().Id;
            var trauma = entities.System<TraumaSystem>();
            Assert.That(trauma.TryInflictTrauma((torso, entities.GetComponent<WoundableComponent>(torso)), "VeinsDamage", 40), Is.True);

            var damage = entities.System<DamageableSystem>();
            damage.SetAllDamage(patient, entities.GetComponent<DamageableComponent>(patient), 0);
            var healing = new DamageSpecifier();
            healing.DamageDict["Piercing"] = -100;
            damage.TryChangeDamage(torso, healing, ignoreResistances: true, canSever: false);
            Assert.That(trauma.HasWoundableTrauma(torso, "VeinsDamage"), Is.True);

            var surgery = entities.System<SurgerySystem>();
            var step = surgery.GetSingleton("DLSurgeryStepRepairVessels").Value;
            var tools = surgery.GetStepToolRequirements(step);
            Assert.That(tools, Does.Contain(Loc.GetString("dl-surgery-tool-stitches")));
            Assert.That(tools, Does.Contain(prototypes.Index<EntityPrototype>("OmnimedTool").Name));
            Assert.That(surgery.CanPerformStep(patient, patient, torso, step, false), Is.True);
            var repair = new SurgeryStepEvent(patient, patient, torso, [tool], surgery.GetSingleton("DLSurgeryStopInternalBleeding").Value);
            entities.EventBus.RaiseLocalEvent(step, ref repair);
            Assert.That(trauma.HasWoundableTrauma(torso, "VeinsDamage"), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MedicalTechFabPrintsSurgicalSuturesAndKitsSupplyThem()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var printer = entities.SpawnEntity("MedicalTechFab", map.GridCoords);
            entities.GetComponent<ApcPowerReceiverComponent>(printer).Powered = true;
            var lathe = entities.System<LatheSystem>();
            lathe.SetLatheMultipliers(printer, materialUse: 1f, time: 0f);
            var recipe = pair.Server.ProtoMan.Index<LatheRecipePrototype>("MedicalStitches");
            var materials = entities.System<SharedMaterialStorageSystem>();

            Assert.That(lathe.TryGetAvailableRecipes(printer, out var recipes), Is.True);
            Assert.That(recipes!.Contains(recipe.ID), Is.True);
            Assert.That(recipes.Contains("MedicatedSuture"), Is.False);
            Assert.That(lathe.CanProduce(printer, recipe), Is.False);
            Assert.That(materials.TryChangeMaterialAmount(printer, "Steel", 300), Is.True);
            Assert.That(materials.TryChangeMaterialAmount(printer, "Plastic", 10), Is.True);
            Assert.That(lathe.TryAddToQueue(printer, recipe, 1), Is.True);
            Assert.That(lathe.TryStartProducing(printer), Is.True);
            Assert.That(entities.EntityQuery<MetaDataComponent>().Any(meta => meta.EntityPrototype?.ID == "MedicalStitches"), Is.True);

            var containers = entities.System<SharedContainerSystem>();
            foreach (var prototype in new[] { "ClothingBackpackDuffelSurgeryFilled", "ClothingBackpackDuffelSurgeryAdvancedFilled", "ClothingBackpackDuffelSyndicateFilledMedical" })
            {
                var bag = entities.SpawnEntity(prototype, map.GridCoords);
                Assert.That(containers.TryGetContainer(bag, "storagebase", out var storage), Is.True);
                Assert.That(storage.ContainedEntities.Any(item => entities.GetComponent<MetaDataComponent>(item)
                    .EntityPrototype?.ID == "MedicalStitches"), Is.True, prototype);
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("MobHuman")]
    [TestCase("MobVulpkanin")]
    [TestCase("MobFeroxi")]
    public async Task FeedingRemovesBloodAndLeavesAnatomyIntact(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var victim = entities.SpawnEntity(prototype, map.GridCoords);
            var adjacent = map.GridCoords.Offset(Vector2.UnitX);
            entities.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, adjacent, map.Tile.Tile);
            var vampire = entities.SpawnEntity("MobHuman", adjacent);
            var bloodsucker = entities.AddComponent<BloodSuckerComponent>(vampire);
            bloodsucker.UnitsToSucc = 1;
            var bloodstream = entities.System<BloodstreamSystem>();
            var before = bloodstream.GetBloodLevelPercentage(victim);
            var body = entities.System<BodySystem>();
            var wounds = entities.System<WoundSystem>();
            var feeding = entities.System<BloodSuckerSystem>();
            for (var i = 0; i < 16; i++)
                Assert.That(feeding.TrySucc(vampire, victim, bloodsucker), Is.True);

            Assert.That(bloodstream.GetBloodLevelPercentage(victim), Is.LessThan(before));
            Assert.That(entities.HasComponent<DeepLagoonJawFractureComponent>(victim), Is.False);
            foreach (var (id, _) in body.GetBodyChildren(victim))
                if (wounds.TryGetPartIntegrity(id, out var current, out var maximum))
                    Assert.That(current, Is.EqualTo(maximum));
            foreach (var (_, organ) in body.GetBodyOrgans(victim))
                Assert.That(organ.OrganIntegrity, Is.EqualTo(organ.IntegrityCap));
        });
        await pair.CleanReturnAsync();
    }
}
