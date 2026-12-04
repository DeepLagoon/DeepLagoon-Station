using System.Diagnostics.CodeAnalysis;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;

namespace Content.Shared.Body.Systems;

public partial class SharedBodySystem
{
    public bool TryGetRootPart(
        EntityUid bodyId,
        [NotNullWhen(true)] out Entity<BodyPartComponent>? rootPart,
        BodyComponent? body = null)
    {
        rootPart = null;

        if (!Resolve(bodyId, ref body)
            || body.RootContainer?.ContainedEntity is not { } root
            || !TryComp<BodyPartComponent>(root, out var part))
            return false;

        rootPart = (root, part);
        return true;
    }
}
