using Content.Shared.Damage;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;

namespace Content.Server._DeepLagoon.SpaceChunks;

public sealed partial class SpaceChunkSystem
{
    private IEnumerable<MappingDataNode?> PrepareDamageSnapshot(EntityUid uid, EntitySerializer context)
    {
        var damaged = Comp<DamageableComponent>(uid);
        var serialization = _dependencies.Resolve<ISerializationManager>();
        var data = serialization.WriteValueAs<MappingDataNode>(typeof(DamageableComponent), damaged,
            alwaysWrite: true, context: context);
        // Damageable.Damage and DamageSpecifier.DamageDict are read-only to the
        // generic writer. Their existing YAML reader supports explicit types;
        // feed that reader before startup so cached damage totals initialize too.
        data["damage"] = new MappingDataNode
        {
            { "types", serialization.WriteValue(damaged.Damage.DamageDict, alwaysWrite: true, context: context, notNullableOverride: true) },
        };
        yield return data;
    }
}
