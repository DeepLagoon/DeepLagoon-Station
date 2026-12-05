using System.Threading.Tasks;
using Content.Shared.CCVar;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.UnitTesting;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._DeepLagoon;

/// <summary>Storage transactions and server UI authorization do not require a rendering client.</summary>
public abstract class PersonalStorageServerTest : RobustIntegrationTest
{
    protected async Task<(ServerIntegrationInstance Server, TestMapData Map)> StartStorageServer()
    {
        var options = new ServerIntegrationOptions
        {
            ContentStart = true,
            LoadTestAssembly = false,
            ContentAssemblies = PoolManager.Instance.ServerAssemblies,
            Options = new() { LoadConfigAndUserData = false },
        };
        foreach (var (name, value) in PoolManager.Instance.DefaultCvars)
            options.CVarOverrides[name] = value;
        options.CVarOverrides[CCVars.GameDummyTicker.Name] = "true";
        var server = StartServer(options);
        await server.WaitIdleAsync();
        var map = new TestMapData();
        await server.WaitPost(() =>
        {
            var maps = server.EntMan.System<SharedMapSystem>();
            map.MapUid = maps.CreateMap(out map.MapId, runMapInit: true);
            map.Grid = maps.CreateGridEntity(map.MapId);
            map.GridCoords = new EntityCoordinates(map.Grid, 0, 0);
            var tile = server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId;
            maps.SetTile(map.Grid, Vector2i.Zero, new Tile(tile));
        });
        return (server, map);
    }
}
