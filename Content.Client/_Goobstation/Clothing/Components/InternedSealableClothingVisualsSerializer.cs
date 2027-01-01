using System.Collections.Generic;
using Content.Shared.Utility;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Generic;

namespace Content.Client._Goobstation.Clothing.Components;

/// <summary>
///     Interns sealed-clothing visual tables. The visualizer only reads them.
/// </summary>
public sealed class InternedSealableClothingVisualsSerializer :
    InternedDataSerializer<Dictionary<string, List<PrototypeLayerData>>, MappingDataNode>
{
    public InternedSealableClothingVisualsSerializer()
        : base(new DictionarySerializer<string, List<PrototypeLayerData>>())
    {
    }
}
