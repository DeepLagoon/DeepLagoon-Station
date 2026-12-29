using System.Numerics;
using Content.Client._DeepLagoon.ShuttleParking;
using Content.Shared._DeepLagoon.ShuttleParking;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests.Client;

[TestFixture]
public sealed class ParkingRepairViewTest
{
    [Test]
    public void RequiredDeckExcludesReplacementTilesButIncludesEmptyCellsWithObjects()
    {
        var repair = new ParkingRepairView
        {
            Parts =
            [
                new("t:-2:0", "Палуба", "", new Vector2(-1.5f, .5f), Angle.Zero, 1, "tiles", .5, 1),
                new("t:-1:0", "Палуба", "", new Vector2(-.5f, .5f), Angle.Zero, 1, "tiles", .5, 1),
            ],
            Current =
            [
                new("Cable", new Vector2(-1.5f, .5f), Angle.Zero, 0),
                new("", new Vector2(-.5f, .5f), Angle.Zero, 2),
            ],
        };

        var floors = ParkingBoundUserInterface.MissingFloors(repair);
        Assert.That(floors, Has.Count.EqualTo(1));
        Assert.That(floors[new Vector2(-1.2f, .8f).Floored()], Is.EqualTo("t:-2:0"));
    }
}
