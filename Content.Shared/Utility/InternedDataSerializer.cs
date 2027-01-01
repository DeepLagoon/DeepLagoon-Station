using System.Collections.Concurrent;
using Robust.Shared.IoC;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Validation;
using Robust.Shared.Serialization.TypeSerializers.Interfaces;

namespace Content.Shared.Utility;

/// <summary>
///     Shared base for serializers of prototype data that must be allocated once and reused by every entity.
/// </summary>
/// <remarks>
///     The canonical YAML form is used as an in-memory intern key. <see cref="CreateCopy"/> returns the
///     canonical instance instead of cloning it. Only use this for fields that are never mutated in place.
///     No data is written to disk and no entity is removed or delayed.
/// </remarks>
public abstract class InternedDataSerializer<T, TNode> : ITypeSerializer<T, TNode>, ITypeCopyCreator<T>
    where TNode : DataNode
{
    private static readonly ConcurrentDictionary<string, T> Interned = new();

    private readonly ITypeSerializer<T, TNode> _inner;

    protected InternedDataSerializer(ITypeSerializer<T, TNode> inner)
    {
        _inner = inner;
    }

    /// <summary>
    ///     Builds the canonical in-memory key for a loaded value.
    /// </summary>
    protected virtual string GetKey(
        T value,
        ISerializationManager serializationManager,
        IDependencyCollection dependencies,
        ISerializationContext? context)
        => _inner.Write(serializationManager, value, dependencies, context: context).ToString();

    public ValidationNode Validate(
        ISerializationManager serializationManager,
        TNode node,
        IDependencyCollection dependencies,
        ISerializationContext? context = null)
        => _inner.Validate(serializationManager, node, dependencies, context);

    public T Read(
        ISerializationManager serializationManager,
        TNode node,
        IDependencyCollection dependencies,
        SerializationHookContext hookCtx,
        ISerializationContext? context = null,
        ISerializationManager.InstantiationDelegate<T>? instanceProvider = null)
    {
        var value = _inner.Read(serializationManager, node, dependencies, hookCtx, context, instanceProvider);
        var key = GetKey(value, serializationManager, dependencies, context);
        return Interned.GetOrAdd(key, value);
    }

    public DataNode Write(
        ISerializationManager serializationManager,
        T value,
        IDependencyCollection dependencies,
        bool alwaysWrite = false,
        ISerializationContext? context = null)
        => _inner.Write(serializationManager, value, dependencies, alwaysWrite, context);

    public T CreateCopy(
        ISerializationManager serializationManager,
        T source,
        IDependencyCollection dependencies,
        SerializationHookContext hookCtx,
        ISerializationContext? context = null)
        => source;
}
