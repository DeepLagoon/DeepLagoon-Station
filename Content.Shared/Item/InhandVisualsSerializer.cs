using System.Collections.Concurrent;
using System.Collections.Generic;
using Content.Shared.Hands.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Validation;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Generic;
using Robust.Shared.Serialization.TypeSerializers.Interfaces;

namespace Content.Shared.Item;

/// <summary>
///     Interns explicit in-hand visuals so all entities spawned from the same prototype
///     share one dictionary instead of allocating a copy per instance.
/// </summary>
/// <remarks>
///     Visual data is never mutated in place by the game. Systems that need a different
///     appearance replace the whole reference (see SharedItemSystem.CopyVisuals), so
///     sharing the canonical instance is safe.
/// </remarks>
public sealed class InhandVisualsSerializer :
    ITypeSerializer<Dictionary<HandLocation, List<PrototypeLayerData>>, MappingDataNode>,
    ITypeCopyCreator<Dictionary<HandLocation, List<PrototypeLayerData>>>
{
    private static readonly ConcurrentDictionary<string, Dictionary<HandLocation, List<PrototypeLayerData>>> Interned = new();

    private readonly DictionarySerializer<HandLocation, List<PrototypeLayerData>> _inner = new();

    public ValidationNode Validate(
        ISerializationManager serializationManager,
        MappingDataNode node,
        IDependencyCollection dependencies,
        ISerializationContext? context = null)
        => _inner.Validate(serializationManager, node, dependencies, context);

    public Dictionary<HandLocation, List<PrototypeLayerData>> Read(
        ISerializationManager serializationManager,
        MappingDataNode node,
        IDependencyCollection dependencies,
        SerializationHookContext hookCtx,
        ISerializationContext? context = null,
        ISerializationManager.InstantiationDelegate<Dictionary<HandLocation, List<PrototypeLayerData>>>? instanceProvider = null)
    {
        var visuals = _inner.Read(serializationManager, node, dependencies, hookCtx, context, instanceProvider);

        // Canonical YAML form uniquely identifies the visual data. This runs once per
        // prototype load, not per spawned entity.
        var key = _inner.Write(serializationManager, visuals, dependencies, context: context).ToString();
        return Interned.GetOrAdd(key, visuals);
    }

    public DataNode Write(
        ISerializationManager serializationManager,
        Dictionary<HandLocation, List<PrototypeLayerData>> value,
        IDependencyCollection dependencies,
        bool alwaysWrite = false,
        ISerializationContext? context = null)
        => _inner.Write(serializationManager, value, dependencies, alwaysWrite, context);

    public Dictionary<HandLocation, List<PrototypeLayerData>> CreateCopy(
        ISerializationManager serializationManager,
        Dictionary<HandLocation, List<PrototypeLayerData>> source,
        IDependencyCollection dependencies,
        SerializationHookContext hookCtx,
        ISerializationContext? context = null)
        => source;
}
