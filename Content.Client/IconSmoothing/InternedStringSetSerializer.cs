using System.Collections.Generic;
using System.Linq;
using System.Text;
using Content.Shared.Utility;
using Robust.Shared.IoC;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Generic;

namespace Content.Client.IconSmoothing;

/// <summary>
///     Interns read-only icon-smoothing group sets.
/// </summary>
public sealed class InternedStringSetSerializer : InternedDataSerializer<HashSet<string>, SequenceDataNode>
{
    public InternedStringSetSerializer() : base(new HashSetSerializer<string>())
    {
    }

    // HashSet order is not significant, so sort before computing the intern key.
    protected override string GetKey(
        HashSet<string> value,
        ISerializationManager serializationManager,
        IDependencyCollection dependencies,
        ISerializationContext? context)
    {
        var builder = new StringBuilder();
        foreach (var entry in value.OrderBy(x => x, StringComparer.Ordinal))
        {
            builder.Append(entry.Length).Append(':').Append(entry).Append('\0');
        }

        return builder.ToString();
    }
}
