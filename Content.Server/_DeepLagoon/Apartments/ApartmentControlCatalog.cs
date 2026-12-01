using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Control;

namespace Content.Server._DeepLagoon.Apartments;

public sealed class ApartmentControlEntry
{
    public string Kind { get; set; } = "item";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Entity { get; set; } = "";
    public long Price { get; set; }
    public string Category { get; set; } = "Декор";
    public bool Enabled { get; set; } = true;
    public int Width { get; set; } = 1;
    public int Height { get; set; } = 1;
    public int MaxCount { get; set; } = 4;
    public bool BlocksMovement { get; set; } = true;
    public bool AllowsOverlap { get; set; }
    public bool CanRotate { get; set; } = true;
    public string Layer { get; set; } = "Furniture";
    public string Product { get; set; } = "";
    public string Description { get; set; } = "";
    public string Map { get; set; } = "";
    public string OwnerUid { get; set; } = "";
    public bool GrantOnly { get; set; }
    public int ArrivalX { get; set; } = 1;
    public int ArrivalY { get; set; } = 1;
    public bool Builtin { get; set; }
}

public sealed class ApartmentControlRequest
{
    public string Action { get; set; } = "list";
    public string Search { get; set; } = "";
    public string Kind { get; set; } = "item";
    public int Page { get; set; }
    public int ExpectedRevision { get; set; }
    public Guid Operation { get; set; }
    public string Reason { get; set; } = "";
    public string ActorName { get; set; } = "Control";
    public bool Confirmed { get; set; }
    public ApartmentControlEntry? Entry { get; set; }
    public string YamlZ { get; set; } = "";
    public string SourceTemplate { get; set; } = "";
    public string OwnerUid { get; set; } = "";
}

public sealed class ApartmentControlAudit
{
    public string Operation { get; set; } = "";
    public string Hash { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Time { get; set; } = "";
    public ApartmentControlEntry? Before { get; set; }
    public ApartmentControlEntry? After { get; set; }
    public string GrantOwner { get; set; } = "";
    public bool Granted { get; set; }
}

public sealed class ApartmentControlDocument
{
    public int Version { get; set; } = 1;
    public int Revision { get; set; }
    public Dictionary<string, ApartmentControlEntry> Entries { get; set; } = new();
    public List<ApartmentControlAudit> History { get; set; } = new();
    public ApartmentControlDocument Copy() => JsonSerializer.Deserialize<ApartmentControlDocument>(JsonSerializer.Serialize(this, ControlApiSystem.Json), ControlApiSystem.Json)!;
    public static ApartmentControlDocument Load(string path)
    {
        if (!File.Exists(path)) return new();
        var result = JsonSerializer.Deserialize<ApartmentControlDocument>(File.ReadAllText(path), ControlApiSystem.Json) ?? throw new InvalidDataException("Пустой каталог Control");
        if (result.Version != 1 || result.Entries.Count > 2000) throw new InvalidDataException("Неподдерживаемый каталог Control");
        return result;
    }
    public Task Save(string path) => Task.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, ControlApiSystem.Json);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".next";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes); file.Flush(true); }
            if (File.Exists(path)) File.Copy(path, path + ".before-" + Revision + ".json", true);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    });
}
