using System.IO;
using Content.Shared.FixedPoint;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Validation;
using Robust.Shared.Serialization.TypeSerializers.Interfaces;

namespace Content.Server.Xenoarchaeology.XenoArtifacts;

/// <summary>
/// Node counters have a small, explicit schema. Reading them as object makes legacy
/// !type:Int32 values go through abstract-type resolution and aborts grid loading.
/// Keep the old tags readable without resolving arbitrary types from a saved ship.
/// </summary>
public sealed class ArtifactNodeDataSerializer :
    ITypeSerializer<Dictionary<string, object>, MappingDataNode>,
    ITypeCopyCreator<Dictionary<string, object>>
{
    private static Type ValueType(string key, DataNode node)
    {
        var type = key switch
        {
            "nodeDataSpawnAmount" => typeof(int),
            "nodeDataVolumeSpawned" => typeof(FixedPoint2),
            "nodeDataChemicalList" => typeof(List<string>),
            _ => node.Tag switch
            {
                "!type:Int32" => typeof(int),
                "!type:FixedPoint2" => typeof(FixedPoint2),
                "!type:List`1" => typeof(List<string>),
                _ => throw new InvalidDataException($"Unsupported artifact node data: {key} ({node.Tag}).")
            }
        };
        if (node.Tag != null && node.Tag != "!type:" + type.Name)
            throw new InvalidDataException($"Unexpected artifact node data type for {key}: {node.Tag}.");
        return type;
    }

    private static DataNode Untagged(DataNode node)
    {
        var copy = node.Copy();
        copy.Tag = null;
        return copy;
    }

    public Dictionary<string, object> Read(ISerializationManager manager, MappingDataNode node,
        IDependencyCollection dependencies, SerializationHookContext hookCtx,
        ISerializationContext? context = null,
        ISerializationManager.InstantiationDelegate<Dictionary<string, object>>? instanceProvider = null)
    {
        var result = instanceProvider?.Invoke() ?? new Dictionary<string, object>(node.Count);
        result.Clear();
        foreach (var (key, value) in node)
            result.Add(key, manager.Read(ValueType(key, value), Untagged(value), hookCtx, context)!);
        return result;
    }

    public DataNode Write(ISerializationManager manager, Dictionary<string, object> value,
        IDependencyCollection dependencies, bool alwaysWrite = false, ISerializationContext? context = null)
    {
        var result = new MappingDataNode(value.Count);
        foreach (var (key, item) in value)
        {
            var data = item switch
            {
                int number => manager.WriteValue(number, alwaysWrite, context),
                FixedPoint2 volume => manager.WriteValue(volume, alwaysWrite, context),
                List<string> chemicals => manager.WriteValue(chemicals, alwaysWrite, context, notNullableOverride: true),
                _ => throw new InvalidDataException($"Unsupported artifact node data: {key} ({item?.GetType()}).")
            };
            data.Tag = "!type:" + item.GetType().Name;
            ValueType(key, data);
            result.Add(key, data);
        }
        return result;
    }

    public ValidationNode Validate(ISerializationManager manager, MappingDataNode node,
        IDependencyCollection dependencies, ISerializationContext? context = null)
    {
        var result = new Dictionary<ValidationNode, ValidationNode>();
        foreach (var (key, value) in node)
        {
            ValidationNode validated;
            try { validated = manager.ValidateNode(ValueType(key, value), Untagged(value), context); }
            catch (InvalidDataException e) { validated = new ErrorNode(value, e.Message); }
            result.Add(new ValidatedValueNode(node.GetKeyNode(key)), validated);
        }
        return new ValidatedMappingNode(result);
    }

    public Dictionary<string, object> CreateCopy(ISerializationManager manager,
        Dictionary<string, object> source, IDependencyCollection dependencies,
        SerializationHookContext hookCtx, ISerializationContext? context = null)
        => CopyData(source);

    public static Dictionary<string, object> CopyData(Dictionary<string, object> source)
    {
        var result = new Dictionary<string, object>(source.Count);
        foreach (var (key, value) in source)
            result.Add(key, value is List<string> list ? new List<string>(list) : value);
        return result;
    }
}
