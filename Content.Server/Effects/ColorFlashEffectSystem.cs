using Content.Shared.Effects;
using Robust.Shared.Player;

namespace Content.Server.Effects;

public sealed class ColorFlashEffectSystem : SharedColorFlashEffectSystem
{
    public override void RaiseEffect(Color color, List<EntityUid> entities, Filter filter)
    {
        var targets = new List<NetEntity>(entities.Count);
        foreach (var uid in entities)
        {
            // Damage callbacks can delete a hit target before its visual effect is sent.
            if (TryComp<MetaDataComponent>(uid, out var metadata) &&
                metadata.EntityLifeStage < EntityLifeStage.Terminating)
                targets.Add(GetNetEntity(uid, metadata));
        }

        if (targets.Count > 0)
            RaiseNetworkEvent(new ColorFlashEffectEvent(color, targets), filter);
    }
}
