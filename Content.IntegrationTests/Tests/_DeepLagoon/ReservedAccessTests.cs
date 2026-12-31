using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.GameTicking;
using Content.Server.Station.Systems;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Construction.Components;
using Content.Shared.Inventory;
using Content.Shared.Maps;
using Content.Shared.PDA;
using Content.Shared.Players.PlayTimeTracking;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Content.Shared.Station.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ReservedAccessTests
{
    [Test]
    public async Task StaffHaveLocalIdentificationAndVisitorsCanReachRooms()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true,
            Connected = false,
            DummyTicker = true,
        });

        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var map = em.System<SharedMapSystem>().CreateMap(out var id, runMapInit: true);
            var grid = em.System<GameTicker>().MergeGameMap(prototypes.Index<GameMapPrototype>(new ProtoId<GameMapPrototype>("DLReserved")), id).Single();
            var station = em.GetComponent<StationMemberComponent>(grid).Station;
            var inventory = em.System<InventorySystem>();
            var access = em.System<AccessReaderSystem>();
            var spawning = em.System<StationSpawningSystem>();
            var boards = new Dictionary<(int, int), List<EntityUid>>();
            var firelocks = new List<EntityUid>();
            var installedVendors = new HashSet<Vector2>();
            var gateways = new List<Vector2>();
            var query = em.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out var transform, out var meta))
            {
                if (transform.ParentUid != grid || meta.EntityPrototype == null)
                    continue;
                if (meta.EntityPrototype.ID == "DLGatewayReservedHotel")
                    gateways.Add(transform.LocalPosition);
                if (meta.EntityPrototype.ID == "VendingMachineLustWish")
                {
                    var position = transform.LocalPosition;
                    Assert.That(position.X - MathF.Floor(position.X), Is.EqualTo(0.5f));
                    Assert.That(position.Y - MathF.Floor(position.Y), Is.EqualTo(0.5f));
                    Assert.That(installedVendors.Add(position), Is.True, $"Overlapping vendors at {position}");
                    Assert.That(transform.Anchored, Is.True);
#pragma warning disable RA0002 // Map fixtures must stay fastened even though delivered stock is portable.
                    Assert.That(em.GetComponent<AnchorableComponent>(uid).Flags.HasFlag(AnchorableFlags.Unanchorable), Is.False, $"Vendor at {position}");
#pragma warning restore RA0002
                }
                if (!em.HasComponent<AccessReaderComponent>(uid) ||
                    !em.HasComponent<Content.Shared.Doors.Components.DoorComponent>(uid))
                    continue;
                // Emergency override and the normal airlock on the same tile have separate readers.
                if (meta.EntityPrototype.ID.StartsWith("Firelock", StringComparison.Ordinal))
                {
                    firelocks.Add(uid);
                    continue;
                }

                var p = transform.LocalPosition;
                var cell = ((int) MathF.Floor(p.X), (int) MathF.Floor(p.Y));
                if (!boards.TryGetValue(cell, out var list))
                    boards[cell] = list = new List<EntityUid>();
                list.Add(uid);
            }

            Assert.That(installedVendors, Has.Count.EqualTo(17));
            Assert.That(gateways, Is.EqualTo(new[] { new Vector2(-7.5f, 2.5f) }));
            Assert.That(firelocks, Has.Count.EqualTo(22));
            var restricted = new Dictionary<(int, int), string>
            {
                [(62, 33)] = "Management",
                [(68, -2)] = "Management",
                [(73, -2)] = "Management",
                [(8, 6)] = "Management",
                [(41, 37)] = "Security",
                [(46, 34)] = "Security",
                [(46, 4)] = "Security",
                [(48, 8)] = "Security",
                [(50, 10)] = "Security",
                [(51, 0)] = "Medical",
                [(51, 5)] = "Medical",
                [(52, 3)] = "Medical",
                [(50, -4)] = "Medical",
                [(52, -4)] = "Medical",
                [(56, -8)] = "Medical",
                [(18, -4)] = "Service",
                [(13, 10)] = "Service",
                [(18, 8)] = "Service",
                [(4, -3)] = "Service",
                [(21, 5)] = "Service",
                [(11, -11)] = "Service",
                [(62, -40)] = "Service",
                [(67, 3)] = "Service",
            };
            var publicDoors = new (int, int)[]
            {
                (-8, -1), (-5, 2), (62, -2), (49, -2), (14, 1),
                (67, 26), (62, 17), (67, 19), (62, 26), (67, 33), (67, 11),
                (67, -10), (62, -11), (67, -24), (67, -30), (67, -38), (62, -32),
            };
            Assert.That(boards[(18, 8)], Has.Count.EqualTo(1));
            void CheckDoors(EntityUid mob, string role, string[] allowed)
            {
                foreach (var door in firelocks)
                    Assert.That(access.IsAllowed(mob, door), Is.EqualTo(allowed.Contains("Service")), $"{role} firelock");

                foreach (var (cell, level) in restricted)
                {
                    foreach (var door in boards[cell])
                        Assert.That(access.IsAllowed(mob, door), Is.EqualTo(allowed.Contains(level)), $"{role} at {cell}");
                }

                foreach (var cell in publicDoors)
                {
                    foreach (var door in boards[cell])
                        Assert.That(access.IsAllowed(mob, door), Is.True, $"{role} at public door {cell}");
                }
            }

            var visitor = em.SpawnAttachedTo("MobHuman", new EntityCoordinates(grid, 64.5f, 0.5f));
            CheckDoors(visitor, "Visitor", Array.Empty<string>());
            foreach (var (role, hours, levels) in new (string, int, string[])[]
            {
                ("Guard", 24, ["Security", "Service"]),
                ("Doctor", 0, ["Medical", "Service"]),
                ("Worker", 0, ["Service"]),
                ("Manager", 48, ["Security", "Medical", "Service", "Management"]),
            })
            {
                var job = prototypes.Index<JobPrototype>("DLReserved" + role);
                var playtime = new Dictionary<string, TimeSpan>();
                bool Eligible() => job.Requirements?.All(r => r.Check(em, prototypes, null, playtime, out _)) ?? true;
                Assert.That(Eligible(), Is.EqualTo(hours == 0), role);
                if (hours > 0)
                {
                    playtime[PlayTimeTrackingShared.TrackerOverall] = TimeSpan.FromHours(hours) - TimeSpan.FromMinutes(1);
                    Assert.That(Eligible(), Is.False, role);
                    playtime[PlayTimeTrackingShared.TrackerOverall] = TimeSpan.FromHours(hours);
                    Assert.That(Eligible(), Is.True, role);
                }

                var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human").WithName("Reserved " + role);
                var mob = spawning.SpawnPlayerMob(new EntityCoordinates(grid, 64.5f, 0.5f), job.ID, profile, station);
                Assert.That(inventory.TryGetSlotEntity(mob, "id", out var pda), Is.True, role);
                var card = em.GetComponent<PdaComponent>(pda.Value).ContainedId;
                Assert.That(card, Is.Not.Null);
                var identity = em.GetComponent<IdCardComponent>(card.Value);
                Assert.That(identity.FullName, Is.EqualTo(profile.Name));
                Assert.That(identity.LocalizedJobTitle, Is.EqualTo(job.LocalizedName));
                Assert.That(em.GetComponent<AccessComponent>(card.Value).Tags.Select(t => t.Id),
                    Is.EquivalentTo(levels.Append("Staff").Select(t => "DLReserved" + t)), role);
                Assert.That(inventory.TryGetSlotEntity(mob, "pocket1", out var terminal), Is.True, role);
                Assert.That(em.GetComponent<MetaDataComponent>(terminal.Value).EntityPrototype?.ID,
                    Is.EqualTo(role == "Manager" ? "PaymentTerminalReservedManager" : "PaymentTerminalReserved"));
                CheckDoors(mob, role, levels);
            }

            em.DeleteEntity(station);
            em.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }
}
