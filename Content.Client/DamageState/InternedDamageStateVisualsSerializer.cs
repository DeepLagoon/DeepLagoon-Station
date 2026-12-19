using System.Collections.Generic;
using Content.Shared.Mobs;
using Content.Shared.Utility;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Generic;

namespace Content.Client.DamageState;

/// <summary>
///     Interns damage-state visual tables used by mob prototypes.
/// </summary>
/// <remarks>
///     The visualizer only reads these tables with TryGetValue.
/// </remarks>
public sealed class InternedDamageStateVisualsSerializer :
    InternedDataSerializer<
        Dictionary<MobState, Dictionary<DamageStateVisualLayers, string>>,
        MappingDataNode>
{
    public InternedDamageStateVisualsSerializer()
        : base(new DictionarySerializer<MobState, Dictionary<DamageStateVisualLayers, string>>())
    {
    }
}
