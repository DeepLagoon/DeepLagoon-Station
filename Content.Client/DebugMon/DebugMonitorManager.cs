using Content.Client.Administration.Managers;
using Content.Client.Ghost;
using Content.Shared.CCVar;
using Robust.Client;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;

namespace Content.Client.DebugMon;

/// <summary>
/// This handles preventing certain debug monitors from being usable by non-admins.
/// </summary>
internal sealed partial class DebugMonitorManager
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IClientAdminManager _admin = default!;
    [Dependency] private IUserInterfaceManager _userInterface = default!;
    [Dependency] private IBaseClient _baseClient = default!;
    [Dependency] private IEntityManager _entities = default!;

    private bool _hiddenForGhost;

    public void FrameUpdate()
    {
        var level = _baseClient.RunLevel;
        if (!level.IsInGameLike() || _admin.IsActive())
        {
            // ClientAdminManager restores the panel when admin rights become active.
            _hiddenForGhost = false;
            return;
        }

        var ghost = _entities.System<GhostSystem>().IsGhost;
        var hide = ghost || (level == ClientRunLevel.InGame && _cfg.GetCVar(CCVars.DebugCoordinatesAdminOnly));
        // Reapply even after "monitor +all", but restore only once on returning to a body.
        if (hide || _hiddenForGhost)
            _userInterface.DebugMonitors.SetMonitor(DebugMonitor.Coords, !hide);

        _hiddenForGhost = ghost;
    }
}
