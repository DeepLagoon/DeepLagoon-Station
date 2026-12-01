using Robust.Shared.Serialization;
using Content.Shared._DeepLagoon.Mapping;

namespace Content.Shared._DeepLagoon.Apartments;

[RegisterComponent]
public sealed partial class ApartmentGridComponent : Component;

[RegisterComponent]
public sealed partial class ApartmentTerminalComponent : Component;

[RegisterComponent]
public sealed partial class ApartmentResidentComponent : Component;

[Serializable, NetSerializable]
public sealed class ApartmentMapFurniture
{
    public ApartmentPlacement Baseline = new();
    public string Prototype = "";
    public string Name = "";
    public bool BlocksMovement;
    public bool AllowsOverlap;
    public bool CanRotate = true;

    public ApartmentFurniturePrototype Definition() => new()
    {
        ID = Baseline.Furniture, Name = Name, Entity = Prototype, MaxCount = 1,
        BlocksMovement = BlocksMovement, ExistingOnly = true, AllowsOverlap = AllowsOverlap, CanRotate = CanRotate
    };
}

[Serializable, NetSerializable]
public sealed class ApartmentRoomScene
{
    public int X, Y, Width, Height;
    public readonly List<GridEditorItem> Tiles = new();
    public readonly List<GridEditorItem> Objects = new();
    public readonly HashSet<Vector2i> Restricted = new();
    public readonly HashSet<Vector2i> Walls = new();
    public readonly HashSet<Vector2i> Occupied = new();
    public readonly HashSet<Vector2i> Blocked = new();
}

[Serializable, NetSerializable]
public sealed class ApartmentEditorEvent(NetEntity grid, string template, int revision, Guid token,
    List<ApartmentPlacement> layout, Dictionary<string, NetEntity> entities, ApartmentRoomScene? scene = null, int number = 0,
    List<ApartmentMapFurniture>? mapFurniture = null, bool lobby = false, string[]? ownedFurniture = null, List<ApartmentPlacement>? stored = null, ApartmentLiveCatalog? catalog = null) : EntityEventArgs
{
    public readonly ApartmentLiveCatalog? Catalog = catalog;
    public readonly List<ApartmentPlacement> Stored = stored ?? new();
    public readonly string[] OwnedFurniture = ownedFurniture ?? [];
    public readonly bool Lobby = lobby;
    public readonly NetEntity Grid = grid;
    public readonly string Template = template;
    public readonly int Revision = revision;
    public readonly Guid Token = token;
    public readonly List<ApartmentPlacement> Layout = layout;
    public readonly Dictionary<string, NetEntity> Entities = entities;
    public readonly ApartmentRoomScene? Scene = scene;
    public readonly int Number = number;
    public readonly List<ApartmentMapFurniture> MapFurniture = mapFurniture ?? new();
}

[Serializable, NetSerializable]
public sealed class ApartmentApplyEvent(Guid token, int revision, List<ApartmentPlacement> layout) : EntityEventArgs
{
    public readonly Guid Token = token;
    public readonly int Revision = revision;
    public readonly List<ApartmentPlacement> Layout = layout;
}

[Serializable, NetSerializable]
public sealed class ApartmentActionEvent(string action) : EntityEventArgs
{
    public readonly string Action = action;
}

[Serializable, NetSerializable]
public sealed class ApartmentResultEvent(bool success, string message, int revision) : EntityEventArgs
{
    public readonly bool Success = success;
    public readonly string Message = message;
    public readonly int Revision = revision;
}

[Serializable, NetSerializable]
public sealed class ApartmentShopRequest : EntityEventArgs;
[Serializable, NetSerializable]
public sealed class ApartmentShopAction(Guid token, string action, string template = "", Guid order = default, long unitPrice = -1, int page = 0) : EntityEventArgs
{
    public readonly Guid Token = token;
    public readonly string Action = action, Template = template;
    public readonly Guid Order = order;
    public readonly long UnitPrice = unitPrice;
    public readonly int Page = page;
}
[Serializable, NetSerializable]
public sealed class ApartmentShopEntry
{
    public string Id = "", Name = "", Category = "", Entity = "";
    public string Description = "";
    public int Width, Height, Popularity;
    public int MaxCount;
    public long Price;
    public bool Owned, Selected;
}
[Serializable, NetSerializable]
public sealed class ApartmentShopPreview(Guid token, string template, ApartmentRoomScene? scene, string error = "") : EntityEventArgs
{
    public readonly Guid Token = token;
    public readonly string Template = template, Error = error;
    public readonly ApartmentRoomScene? Scene = scene;
}
[Serializable, NetSerializable]
public sealed class ApartmentShopState(Guid token, List<ApartmentShopEntry> templates, int number, bool lobby, bool legacy, string message, List<ApartmentShopEntry>? furniture = null, long balance = -1, Guid pendingItemOrder = default) : EntityEventArgs
{
    public readonly Guid Token = token;
    public readonly List<ApartmentShopEntry> Templates = templates;
    public readonly List<ApartmentShopEntry> Furniture = furniture ?? [];
    public readonly long Balance = balance;
    public readonly Guid PendingItemOrder = pendingItemOrder;
    public readonly int Number = number;
    public readonly bool Lobby = lobby, Legacy = legacy;
    public readonly string Message = message;
}
