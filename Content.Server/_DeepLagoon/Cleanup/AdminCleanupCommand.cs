using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;

namespace Content.Server._DeepLagoon.Cleanup;

[AdminCommand(AdminFlags.Server)]
public sealed partial class AdminCleanupCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;

    public string Command => "dlcleanup";
    public string Description => "Порционная очистка мира с защитой игроков и предварительным списком.";
    public string Help => "dlcleanup preview <aged|cleanbots|dead-npcs|peaceful-npcs|floor|space|grids|park-ships|sleep-paused>\n" +
        "dlcleanup <status|apply|stop|undo> <operation>\n" +
        "dlcleanup <list|blocked> <operation> [offset]\n" +
        "dlcleanup keep <netEntity>; dlcleanup destinations; dlcleanup destination <civilian|criminal|tsfmc|mmc|pdv> <netEntity>";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length == 0) { shell.WriteLine(Help); return; }
        try { shell.WriteLine(_entities.System<AdminCleanupSystem>().Execute(shell.Player, args)); }
        catch (ArgumentException ex) { shell.WriteError(ex.Message + "\n" + Help); }
        catch (InvalidOperationException ex) { shell.WriteError(ex.Message); }
    }

    public CompletionResult GetCompletion(IConsoleShell shell, string[] args) => args.Length switch
    {
        1 => CompletionResult.FromHintOptions(["preview", "status", "list", "blocked", "apply", "stop", "undo", "keep", "destinations", "destination"], Help),
        2 when args[0] == "preview" => CompletionResult.FromHintOptions(AdminCleanupSystem.ModeNames, "Режим очистки"),
        2 when args[0] == "destination" => CompletionResult.FromHintOptions(AdminCleanupSystem.RouteNames, "Фракция высадки"),
        _ => CompletionResult.Empty,
    };
}
