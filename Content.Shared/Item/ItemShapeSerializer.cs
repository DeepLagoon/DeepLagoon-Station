using System.Collections.Generic;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Generic;
using Content.Shared.Utility;

namespace Content.Shared.Item;

/// <summary>
///     Interns explicit item shapes so every instance of a prototype shares one list.
/// </summary>
/// <remarks>
///     Shapes are replaced as a whole by SharedItemSystem.SetShape; no system mutates the list in place.
/// </remarks>
public sealed class ItemShapeSerializer : InternedDataSerializer<List<Box2i>, SequenceDataNode>
{
    public ItemShapeSerializer() : base(new ListSerializers<Box2i>())
    {
    }
}
