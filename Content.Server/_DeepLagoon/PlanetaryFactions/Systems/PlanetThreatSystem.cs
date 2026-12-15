using System;
using System.Linq;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server.Administration;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class PlanetThreatSystem : EntitySystem
{
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly IConsoleHost _consoleHost = default!;
    [Dependency] private readonly SharedMapSystem _maps = default!;

    private static readonly (PlanetThreatLevel Level, int Weight)[] ThreatWeights =
    {
        (PlanetThreatLevel.Peaceful1, 225),
        (PlanetThreatLevel.Peaceful2, 225),
        (PlanetThreatLevel.Frontier3, 116),
        (PlanetThreatLevel.Frontier4, 117),
        (PlanetThreatLevel.Frontier5, 117),
        (PlanetThreatLevel.WarZone6, 70),
        (PlanetThreatLevel.WarZone7, 60),
        (PlanetThreatLevel.WarZone8, 55),
        (PlanetThreatLevel.BlackSite9, 12),
        (PlanetThreatLevel.Omega10, 3),
    };

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlanetDirectorComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PlanetDirectorComponent, MapInitEvent>(OnMapInit);
        _consoleHost.RegisterCommand("setplanetthreat", "Set planet threat level: setplanetthreat <mapId> <1-10>", "setplanetthreat <mapId> <level>", SetPlanetThreatCommand);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _consoleHost.UnregisterCommand("setplanetthreat");
    }

    private void OnStartup(EntityUid uid, PlanetDirectorComponent comp, ComponentStartup args)
    {
        comp.IsManhuntActive = comp.ThreatLevel == PlanetThreatLevel.Omega10;
    }

    private void OnMapInit(EntityUid uid, PlanetDirectorComponent comp, MapInitEvent args)
    {
        // If left default, assign weighted.
        if (comp.ThreatLevel == PlanetThreatLevel.Peaceful1 && !comp.IsManhuntActive)
            AssignWeightedThreat(uid, comp);

        comp.IsManhuntActive = comp.ThreatLevel == PlanetThreatLevel.Omega10;
        Dirty(uid, comp);
    }

    public void AssignWeightedThreat(EntityUid uid, PlanetDirectorComponent comp)
    {
        var hasHigh = HasOtherHighThreatPlanet(uid);
        var rolled = RollThreatLevel(_random, hasHigh);
        if (hasHigh && rolled >= PlanetThreatLevel.WarZone8)
            rolled = RollThreatLevel(_random, true);
        comp.ThreatLevel = rolled;
        comp.IsManhuntActive = rolled == PlanetThreatLevel.Omega10;
    }

    public static PlanetThreatLevel RollThreatLevel(IRobustRandom random, bool hasHighThreat)
    {
        var available = hasHighThreat
            ? ThreatWeights.Where(x => x.Level < PlanetThreatLevel.WarZone8).ToArray()
            : ThreatWeights;
        var total = available.Sum(x => x.Weight);
        var roll = random.Next(1, total + 1);
        var cumulative = 0;
        foreach (var (level, weight) in available)
        {
            cumulative += weight;
            if (roll <= cumulative)
                return level;
        }
        return available[^1].Level;
    }

    public bool HasOtherHighThreatPlanet(EntityUid exceptMapUid)
    {
        var query = EntityQueryEnumerator<PlanetDirectorComponent>();
        while (query.MoveNext(out var uid, out var director))
        {
            if (uid == exceptMapUid) continue;
            if (director.ThreatLevel >= PlanetThreatLevel.WarZone8) return true;
        }
        return false;
    }

    public bool TrySetThreatLevel(MapId mapId, PlanetThreatLevel level, out string message)
    {
        if (!_maps.MapExists(mapId))
        {
            message = $"Map {mapId} does not exist.";
            return false;
        }

        var mapUid = _maps.GetMapOrInvalid(mapId);
        if (!TryComp<PlanetDirectorComponent>(mapUid, out var director))
        {
            message = $"Map {mapId} has no PlanetDirectorComponent.";
            return false;
        }

        if (level >= PlanetThreatLevel.WarZone8 && HasOtherHighThreatPlanet(mapUid))
        {
            message = "Cannot set threat level 8+ because another planet with threat 8+ already exists this round.";
            return false;
        }

        director.ThreatLevel = level;
        director.IsManhuntActive = level == PlanetThreatLevel.Omega10;
        Dirty(mapUid, director);
        message = $"Planet {mapId} threat set to {(int) level} ({level}). Manhunt={director.IsManhuntActive}.";
        return true;
    }

    [AdminCommand(AdminFlags.Mapping)]
    private void SetPlanetThreatCommand(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 2)
        {
            shell.WriteError("Usage: setplanetthreat <mapId> <level 1-10>");
            return;
        }
        if (!int.TryParse(args[0], out var mapInt) || !int.TryParse(args[1], out var levelInt) || levelInt < 1 || levelInt > 10)
        {
            shell.WriteError("Invalid args. Usage: setplanetthreat <mapId> <level 1-10>");
            return;
        }

        if (!TrySetThreatLevel(new MapId(mapInt), (PlanetThreatLevel) levelInt, out var msg))
            shell.WriteError(msg);
        else
            shell.WriteLine(msg);
    }
}
