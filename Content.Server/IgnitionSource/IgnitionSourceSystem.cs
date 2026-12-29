using Content.Server.Atmos.EntitySystems;
using Content.Shared.IgnitionSource;

namespace Content.Server.IgnitionSource;
public sealed partial class IgnitionSourceSystem : SharedIgnitionSourceSystem
{
    [Dependency] private AtmosphereSystem _atmosphere = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // Most sources are unlit. Only resolve pause state and position for
        // burning ones, preserving the original per-tick order and frequency.
        var metadata = GetEntityQuery<MetaDataComponent>();
        var transforms = GetEntityQuery<TransformComponent>();
        var query = AllEntityQuery<IgnitionSourceComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (!comp.Ignited || !metadata.TryComp(uid, out var meta) || meta.EntityPaused ||
                !transforms.TryComp(uid, out var xform))
                continue;

            if (xform.GridUid is { } gridUid)
            {
                var position = _transform.GetGridOrMapTilePosition(uid, xform);
                // TODO: Should this be happening every single tick?
                _atmosphere.HotspotExpose(gridUid, position, comp.Temperature, 50, uid, true);
            }
        }
    }
}
