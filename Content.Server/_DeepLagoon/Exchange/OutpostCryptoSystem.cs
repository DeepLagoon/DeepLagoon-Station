using System.Linq;
using System.Threading.Tasks;
using Content.Server.Administration.Managers;
using Content.Server.Afk;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Shared.Ghost;
using Content.Shared.GameTicking;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.Exchange;

[CVarDefs]
public sealed class OutpostCryptoCVars
{
    public static readonly CVarDef<bool> Enabled = CVarDef.Create("exchange.outpost_demand", true, CVar.SERVERONLY);
    public static readonly CVarDef<int> Hourly = CVarDef.Create("exchange.outpost_per_player_hour", 2000, CVar.SERVERONLY);
}

public sealed class OutpostCryptoSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IAfkManager _afk = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private GameTicker _ticker = default!;
    private readonly Guid _epoch = Guid.NewGuid();
    private TimeSpan _next;
    private bool _busy;

    public override void Update(float frameTime)
    {
        if (_busy || _timing.RealTime < _next || !_config.GetCVar(OutpostCryptoCVars.Enabled) ||
            !_config.GetCVar(ExchangeCVars.Enabled)) return;
        _next = _timing.RealTime + TimeSpan.FromMinutes(1);
        var active = _ticker.RunLevel != GameRunLevel.InRound || !_config.GetCVar(OutpostCryptoCVars.Enabled) ||
            !_config.GetCVar(ExchangeCVars.Enabled) ? 0 : _players.Sessions.Where(s =>
                !_admins.IsAdmin(s) && !_afk.IsAfk(s) && s.AttachedEntity is { } actor && !HasComp<GhostComponent>(actor) &&
                TryComp<MobStateComponent>(actor, out var mob) && mob.CurrentState is MobState.Alive or MobState.Critical)
            .Select(s => s.UserId).Distinct().Count();
        _ = Sample(active);
    }

    private async Task Sample(int active)
    {
        _busy = true;
        try
        {
            await _db.SampleOutpostCryptoAsync(_epoch, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), active,
                Math.Clamp(_config.GetCVar(OutpostCryptoCVars.Hourly), 0, 100000), _ticker.RoundId);
        }
        catch (Exception e) { Log.Warning($"Outpost cryptocurrency demand postponed ({e.GetType().Name})."); }
        finally { _busy = false; }
    }
}
