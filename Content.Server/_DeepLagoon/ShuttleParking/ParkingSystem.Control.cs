using System.Text.Json;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Control;
using YamlDotNet.RepresentationModel;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    private Task? _controlWrite;

    private static StoredShuttle ParseControlShip(ParkingControlRequest request)
    {
        var ship = JsonSerializer.Deserialize<StoredShuttle>(ControlApiSystem.Unpack(request.ShipZ, 96_000_000)) ?? throw new ArgumentException("Отсутствует снимок корабля");
        if (ship.Grid.Length > 32_000_000) throw new ArgumentException("Снимок корабля слишком большой");
        var yaml = new YamlStream(); yaml.Load(new StringReader(ship.Grid));
        var root = (YamlMappingNode) yaml.Documents.Single().RootNode;
        var grids = (YamlSequenceNode) root["grids"];
        if (grids.Children.Count != 1) throw new ArgumentException("YML должен содержать один грид");
        var uid = grids.Children[0].ToString();
        var entity = ((YamlSequenceNode) root["entities"]).Children.OfType<YamlMappingNode>()
            .SelectMany(group => ((YamlSequenceNode) group["entities"]).Children.OfType<YamlMappingNode>()).Single(e => e["uid"].ToString() == uid);
        var component = ((YamlSequenceNode) entity["components"]).Children.OfType<YamlMappingNode>().Single(c => c["type"].ToString() == "ParkingShuttle");
        if (!Guid.TryParse(component["identity"].ToString(), out var identity) || identity != ship.Identity ||
            !Guid.TryParse(component["owner"].ToString(), out var owner) || owner != request.Owner ||
            !int.TryParse(component["originalPrice"].ToString(), out var price) || price != ship.OriginalPrice)
            throw new ArgumentException("Метаданные YML не совпадают с владельцем и ценой сохранения");
        return ship;
    }

    public async Task<object> ControlMutation(JsonElement payload)
    {
        var request = payload.Deserialize<ParkingControlRequest>(ControlApiSystem.Json) ?? throw new ArgumentException("Некорректный запрос парковки");
        if (!request.Confirmed || request.Operation == Guid.Empty || request.Owner == Guid.Empty || request.Id == Guid.Empty ||
            request.Action is not ("import" or "clear" or "delete" or "grant" or "category" or "transfer") || request.PayloadHash.Length != 64 || (request.Action != "grant" && request.Expected.Length != 64) ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length is < 3 or > 500 || request.ActorName.Length > 100)
            throw new ArgumentException("Некорректные поля изменения парковки");
        if (request.Action is "category" or "grant" && request.Category is < 0 or > 4) throw new ArgumentException("Неверная категория");
        if (request.Action == "transfer" && (request.Target == Guid.Empty || request.Target == request.Owner)) throw new ArgumentException("Неверный новый владелец");
        if (!_busy.Add(request.Owner)) throw new InvalidOperationException("У игрока уже выполняется операция парковки");
        var targetLocked = false;
        try
        {
            if (request.Action == "transfer" && !(targetLocked = _busy.Add(request.Target))) throw new InvalidOperationException("У получателя уже выполняется операция парковки");
            var ship = request.Action == "import" ? await Task.Run(() => ParseControlShip(request)) : null;
            if (request.Action == "import" && ship == null) throw new ArgumentException("В запросе отсутствует корабль");
            await WaitForSaveWriter();
            var write = _store.ControlMutateAsync(request, ship);
            _controlWrite = write;
            var changed = await write;
            return new { message = changed ? "Парковка изменена без остановки сервера; снимок сохранён в журнале" : "Изменение уже применено", operation = request.Operation };
        }
        finally
        {
            _controlWrite = null;
            _busy.Remove(request.Owner);
            if (targetLocked) _busy.Remove(request.Target);
            foreach (var console in _viewers.Keys.ToArray()) RefreshViewers(console);
        }
    }
}
