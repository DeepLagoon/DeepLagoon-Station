using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.Apartments;

[Serializable, NetSerializable]
public sealed class ApartmentLiveFurniture
{
    public string Id = "", Name = "", Entity = "", Category = "", Layer = "Furniture", Product = "";
    public int Width = 1, Height = 1, MaxCount = 4;
    public long Price;
    public bool BlocksMovement = true, AllowsOverlap, CanRotate = true, ExistingOnly, LegacyFree;
    public ApartmentFurniturePrototype Definition() => new()
    {
        ID = Id, Name = Name, Entity = Entity, Category = Category, Layer = Layer, Product = Product,
        Size = new(Width, Height), MaxCount = MaxCount, Price = Price, BlocksMovement = BlocksMovement,
        AllowsOverlap = AllowsOverlap, CanRotate = CanRotate, ExistingOnly = ExistingOnly, LegacyFree = LegacyFree
    };
}

[Serializable, NetSerializable]
public sealed class ApartmentLiveTemplate
{
    public string Id = "", Name = "", Floor = "FloorWood", Wall = "WallSolid";
    public int Width, Height, Version, MaxFurniture, MaxVisitors, ArrivalX, ArrivalY;
    public bool HasMap;
    public List<Vector2i> ReservedCells = new();
    public List<ApartmentPlacement> Furniture = new();
    public ApartmentTemplatePrototype Definition() => new()
    {
        ID = Id, Name = Name, Floor = Floor, Wall = Wall, Width = Width, Height = Height, Version = Version,
        MaxFurniture = MaxFurniture, MaxVisitors = MaxVisitors, Arrival = new(ArrivalX, ArrivalY),
        ReservedCells = ReservedCells, Furniture = Furniture, Map = HasMap ? "/runtime-template" : null
    };
}

[Serializable, NetSerializable]
public sealed class ApartmentLiveCatalog
{
    public ApartmentLiveTemplate Template = new();
    public List<ApartmentLiveFurniture> Furniture = new();
}

[Serializable, NetSerializable]
public sealed class ApartmentCatalogUpdatedEvent(Guid token, ApartmentLiveCatalog catalog) : EntityEventArgs
{
    public readonly Guid Token = token;
    public readonly ApartmentLiveCatalog Catalog = catalog;
}
