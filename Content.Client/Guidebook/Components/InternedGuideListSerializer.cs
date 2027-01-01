using System.Collections.Generic;
using Content.Shared.Guidebook;
using Content.Shared.Utility;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Generic;

namespace Content.Client.Guidebook.Components;

/// <summary>
///     Interns read-only guidebook lists attached to entities.
/// </summary>
public sealed class InternedGuideListSerializer : InternedDataSerializer<List<ProtoId<GuideEntryPrototype>>, SequenceDataNode>
{
    public InternedGuideListSerializer() : base(new ListSerializers<ProtoId<GuideEntryPrototype>>())
    {
    }
}
