using System.Globalization;
using Content.Server.Administration;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Shuttles.Components;
using Content.Shared.Access.Components;
using Content.Shared.Administration;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Robust.Shared.Console;
using Robust.Shared.Map.Components;

namespace Content.Server._NF.Shipyard.Commands;

[AdminCommand(AdminFlags.Server)]
public sealed partial class BindShuttleDeedCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private ISharedAdminLogManager _adminLog = default!;

    public string Command => "dlbindshuttle";
    public string Description => "Привязывает ID-карту к шаттлу и отвязывает все остальные ID-карты этого шаттла.";
    public string Help => "dlbindshuttle <NetID карты> <NetID шаттла>\n" +
        "Пример: dlbindshuttle 639358 5463230\n" +
        "Также принимается префикс n. Владение аккаунтом и парковочные записи не меняются.";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 2)
        {
            shell.WriteError(Help);
            return;
        }

        if (!TryResolve(args[0], out var card))
        {
            shell.WriteError($"ID-карта с NetID «{args[0]}» не найдена.\n{Help}");
            return;
        }

        if (!TryResolve(args[1], out var shuttle))
        {
            shell.WriteError($"Шаттл с NetID «{args[1]}» не найден.\n{Help}");
            return;
        }

        if (!_entities.System<ShipyardSystem>().TryRebindShuttleDeed(card, shuttle, out var removed, out var error))
        {
            shell.WriteError(error);
            return;
        }

        _adminLog.Add(LogType.AdminCommands, LogImpact.High,
            $"{shell.Player?.Name ?? "Server console"} rebound shuttle {_entities.ToPrettyString(shuttle):entity} " +
            $"to ID card {_entities.ToPrettyString(card):entity}, removing {removed} other ID-card deeds.");
        shell.WriteLine($"ГОТОВО: {_entities.GetComponent<MetaDataComponent>(card).EntityName} " +
            $"(n{_entities.GetNetEntity(card)}) → {_entities.GetComponent<MetaDataComponent>(shuttle).EntityName} " +
            $"(n{_entities.GetNetEntity(shuttle)}). Отвязано других ID-карт: {removed}.");
    }

    private bool TryResolve(string value, out EntityUid uid)
    {
        uid = default;
        var number = value.StartsWith('n') || value.StartsWith('N') ? value[1..] : value;
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0
            || !_entities.TryGetEntity(new NetEntity(id), out var entity) || !_entities.EntityExists(entity.Value))
            return false;

        uid = entity.Value;
        return true;
    }

    public CompletionResult GetCompletion(IConsoleShell shell, string[] args) => args.Length switch
    {
        1 => CompletionResult.FromHintOptions(Complete<IdCardComponent>(args[0]), "NetID ID-карты — имя показано в подсказке"),
        2 => CompletionResult.FromHintOptions(Complete<ShuttleComponent>(args[1]), "NetID шаттла — название показано в подсказке"),
        _ => CompletionResult.Empty,
    };

    private List<CompletionOption> Complete<T>(string text) where T : IComponent
    {
        var options = new List<CompletionOption>();
        var prefix = text.StartsWith('n') || text.StartsWith('N') ? text[..1] : string.Empty;
        var query = _entities.AllEntityQueryEnumerator<T, MetaDataComponent>();
        while (options.Count < 50 && query.MoveNext(out var uid, out _, out var meta))
        {
            if (meta.EntityLifeStage >= EntityLifeStage.Terminating
                || typeof(T) == typeof(ShuttleComponent) && !_entities.HasComponent<MapGridComponent>(uid))
                continue;

            var value = prefix + meta.NetEntity;
            if (value.StartsWith(text, StringComparison.Ordinal))
                options.Add(new CompletionOption(value, meta.EntityName));
        }

        return options;
    }
}
