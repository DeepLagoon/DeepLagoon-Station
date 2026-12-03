using Content.Shared.Mind.Components;
using Content.Shared.Roles.Jobs;
using Content.Shared.Stacks;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._NF.Bank;
using Content.Server.Database;
using Content.Server.Interaction;
using Content.Server.Power.Components;
using Content.Shared._DeepLagoon.Exchange;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.Exchange;

public sealed partial class CryptoConverterSystem : EntitySystem
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private ExchangeSystem _exchange = default!;
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private CrashRecoverySystem _recovery = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private InteractionSystem _interaction = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedStackSystem _stacks = default!;
    [Dependency] private IGameTiming _timing = default!;
    private TimeSpan _nextTick;
    private readonly Dictionary<EntityUid, HashSet<EntityUid>> _viewers = new();
    private readonly Dictionary<Guid, long> _refresh = new();
    private readonly Dictionary<Guid, ConversionJob> _jobs = new();
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private sealed class ConversionJob(EntityUid machine, EntityUid escrow, EntityUid crystal, Guid user, CryptoConversionRequest request)
    {
        public readonly EntityUid Machine = machine, Escrow = escrow, Crystal = crystal;
        public readonly Guid User = user;
        public readonly CryptoConversionRequest Request = request;
        public CryptoConversionResult? Result;
        public bool Busy;
        public long RetryAt;
    }

    public override void Initialize()
    {
        SubscribeLocalEvent<CryptoConverterComponent, BoundUIOpenedEvent>(OnOpen);
        SubscribeLocalEvent<CryptoConverterComponent, BoundUIClosedEvent>(OnClose);
        SubscribeLocalEvent<CryptoConverterComponent, CryptoConverterAction>(OnAction);
        SubscribeLocalEvent<CryptoConverterComponent, ComponentShutdown>((uid, _, _) => _viewers.Remove(uid));
    }

    internal CryptoConversionPolicy Policy() => new(
        Math.Clamp(_config.GetCVar(CryptoConverterCVars.Interval), 1, 86400) * 1000L,
        Math.Clamp(_config.GetCVar(CryptoConverterCVars.AverageWindow), 1, 86400) * 1000L,
        Math.Clamp(_config.GetCVar(CryptoConverterCVars.BaseChance), 0, Math.Clamp(_config.GetCVar(CryptoConverterCVars.MaximumChance), 0, 1)),
        Math.Clamp(_config.GetCVar(CryptoConverterCVars.MaximumChance), 0, 1),
        Math.Clamp(_config.GetCVar(CryptoConverterCVars.Coins), 10, 1000) * ExchangeMarket.UnitsPerCoin);

    private bool Powered(EntityUid uid) => _exchange.Enabled && Transform(uid).Anchored &&
        TryComp<ApcPowerReceiverComponent>(uid, out var power) && power.Powered;

    private bool CanUse(EntityUid uid, EntityUid actor) => Exists(uid) && Exists(actor) &&
        TryComp<MobStateComponent>(actor, out var mob) && mob.CurrentState == MobState.Alive &&
        _interaction.InRangeUnobstructed(actor, uid) && _ui.IsUiOpen(uid, CryptoConverterUiKey.Key, actor);

    private void OnOpen(EntityUid uid, CryptoConverterComponent comp, BoundUIOpenedEvent ev)
    {
        if (!_viewers.TryGetValue(uid, out var actors)) _viewers[uid] = actors = [];
        actors.Add(ev.Actor); Send(uid, comp, ev.Actor);
    }

    private void OnClose(EntityUid uid, CryptoConverterComponent comp, BoundUIClosedEvent ev)
    {
        if (_viewers.TryGetValue(uid, out var actors)) actors.Remove(ev.Actor);
    }

    private bool Controls(EntityUid actor, CryptoConverterComponent comp) =>
        TryComp<ActorComponent>(actor, out var attached) && TryComp<BankCharacterComponent>(actor, out var character) &&
        character.User == attached.PlayerSession.UserId.UserId && character.User == comp.User && character.Profile == comp.Profile;

    private async void OnAction(EntityUid uid, CryptoConverterComponent comp, CryptoConverterAction ev)
    {
        if (!CanUse(uid, ev.Actor) || !TryComp<ActorComponent>(ev.Actor, out var attached) || comp.Busy) return;
        var now = Now;
        var user = attached.PlayerSession.UserId.UserId;
        if (_refresh.GetValueOrDefault(user) > now) return;
        _refresh[user] = now + 1000;
        try
        {
            if (ev.Action == "bind")
            {
                if (!TryComp<MindContainerComponent>(ev.Actor, out var mind) ||
                    !EntityManager.System<SharedJobSystem>().MindTryGetJob(mind.Mind, out var job) ||
                    !comp.AllowedCompanies.Contains(job.AssignedCompany.Id) && !comp.AllowedJobs.Contains(job.ID))
                { comp.Status = "faction"; SendAll(uid, comp); return; }
                if (!Powered(uid)) { comp.Status = "power"; SendAll(uid, comp); return; }
                if (comp.Address.Length > 0 && !Controls(ev.Actor, comp)) { Send(uid, comp, ev.Actor); return; }
                if (!_exchange.TryGetAuthenticatedWallet(attached.PlayerSession, out var wallet))
                { comp.Status = "login"; SendAll(uid, comp); return; }
                comp.User = wallet.User; comp.Slot = wallet.Slot; comp.Profile = wallet.Profile;
                comp.Address = wallet.Address; comp.WalletVersion = wallet.Version;
                comp.NextAt = now + Policy().IntervalMs; comp.Status = "bound";
            }
            else if (ev.Action == "stop" && Controls(ev.Actor, comp))
            {
                comp.Address = ""; comp.WalletVersion = Guid.Empty; comp.Status = "stopped";
            }
            var controls = Controls(ev.Actor, comp);
            if ((comp.Address.Length > 0 && controls || ev.Action == "refresh") &&
                _bank.TryGetCharacter(attached.PlayerSession, out _, out _, out var displaySlot))
            {
                var binding = (comp.User, comp.Profile, comp.Address);
                var result = await _db.ReadExchangeAsync(attached.PlayerSession.UserId, displaySlot, now,
                    walletAddress: controls ? comp.Address : "");
                if (!Exists(uid) || binding != (comp.User, comp.Profile, comp.Address)) return;
                if (controls) comp.Balance = result.Wallet.GetValueOrDefault(comp.Asset);
                comp.Spot = result.Market.Spot(comp.Asset);
                comp.Average = CryptoConversionPolicy.Average(result.Market, now, Policy().WindowMs, comp.Asset);
                UpdateProduction(comp, result.Market);
            }
        }
        catch (Exception e)
        {
            comp.Status = "unavailable";
            Log.Warning($"Crypto converter display unavailable ({e.GetType().Name}).");
        }
        if (Exists(uid)) SendAll(uid, comp);
    }

    public override void Update(float frameTime)
    {
        if (_timing.RealTime < _nextTick) return;
        _nextTick = _timing.RealTime + TimeSpan.FromSeconds(1);
        var now = Now;
        foreach (var job in _jobs.Values.ToArray()) if (!job.Busy && now >= job.RetryAt) _ = Process(job);
        var query = EntityQueryEnumerator<CryptoConverterComponent>();
        var started = 0;
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.Busy || comp.Address.Length == 0 || comp.WalletVersion == Guid.Empty || !Powered(uid) || now < comp.NextAt || started >= 8) continue;
            comp.NextAt = now + Policy().IntervalMs;
            comp.Busy = true; started++;
            Begin(uid, comp);
        }
        foreach (var (uid, viewers) in _viewers.ToArray())
            if (TryComp<CryptoConverterComponent>(uid, out var comp)) foreach (var actor in viewers.ToArray()) Send(uid, comp, actor);
    }

    private void UpdateProduction(CryptoConverterComponent comp, ExchangeMarket market)
    {
        var production = market.Pools[comp.Asset].Production;
        comp.HourlyRate = production.HourlyRate; comp.Level = production.Level;
        comp.NextThreshold = ExchangeMarket.Assets.Single(a => a.Id == comp.Asset).Anchor * (decimal)Math.Pow(1.2, comp.Level + 1);
        comp.HoldRemaining = production.Candidate > production.Level
            ? (int)Math.Max(0, (1800000 - (Now - production.CandidateSince)) / 1000) : 1800;
    }

    private async void Begin(EntityUid uid, CryptoConverterComponent comp)
    {
        EntityUid escrow = default, crystal = default;
        try
        {
            var binding = (comp.User, comp.Profile, comp.Address, comp.WalletVersion);
            var state = await _db.ReadExchangeAsync(new(comp.User), comp.Slot, Now, walletAddress: comp.Address);
            if (!Exists(uid) || !Powered(uid) || binding != (comp.User, comp.Profile, comp.Address, comp.WalletVersion))
            { comp.Busy = false; return; }
            comp.Balance = state.Wallet.GetValueOrDefault(comp.Asset);
            comp.Spot = state.Market.Spot(comp.Asset);
            comp.Average = CryptoConversionPolicy.Average(state.Market, Now, Policy().WindowMs, comp.Asset);
            UpdateProduction(comp, state.Market);
            var count = state.Market.Pools[comp.Asset].Production.Quote(comp.Balance, Policy().Units, Policy().IntervalMs);
            if (count < 1)
            { comp.Busy = false; comp.Status = comp.Balance < Policy().Units ? "insufficient_crypto" : "quota"; SendAll(uid, comp); return; }
            escrow = Spawn(null, MapCoordinates.Nullspace);
            crystal = Spawn(comp.RewardPrototype, MapCoordinates.Nullspace);
            _stacks.SetCount(crystal, count);
            _containers.Insert(crystal, _containers.EnsureContainer<Container>(escrow, "conversion"));
            var capture = _recovery.CaptureExternalDelivery(comp.User, comp.Profile, [crystal]);
            var request = new CryptoConversionRequest(Guid.NewGuid(), comp.Slot, comp.Profile, comp.Address,
                comp.WalletVersion, Policy(), _random.NextDouble(), capture, comp.Asset, count);
            var job = new ConversionJob(uid, escrow, crystal, comp.User, request);
            _jobs.Add(request.Operation, job);
            _ = Process(job);
        }
        catch (Exception e)
        {
            if (Exists(escrow)) QueueDel(escrow); if (Exists(crystal)) QueueDel(crystal);
            comp.Busy = false; comp.Status = "unavailable";
            Log.Warning($"Crypto converter preparation failed ({e.GetType().Name}).");
        }
    }

    private async Task Process(ConversionJob job)
    {
        if (job.Busy) return;
        job.Busy = true;
        try
        {
            job.Result ??= await _db.ConvertGoidaAsync(job.User, job.Request, Now);
            if (job.Result.Won)
            {
                var recipient = job.Machine;
                if (!Exists(recipient) || EntityManager.IsQueuedForDeletion(recipient))
                {
                    recipient = EntityUid.Invalid;
                    var bodies = EntityQueryEnumerator<BankCharacterComponent, ActorComponent>();
                    while (bodies.MoveNext(out var body, out var character, out var actor))
                        if (character.User == job.User && character.Profile == job.Request.Profile && actor.PlayerSession.UserId.UserId == job.User)
                        { recipient = body; break; }
                    // Keep the receipt and escrow until the original character can receive the paid item.
                    if (recipient == EntityUid.Invalid) { job.RetryAt = Now + 10000; return; }
                }
                _recovery.AcceptExternalDelivery(job.Request.Delivery, [job.Crystal]);
                _containers.TryRemoveFromContainer(job.Crystal, force: true);
                _transform.DropNextTo(job.Crystal, recipient);
                _audio.PlayPvs(new SoundPathSpecifier("/Audio/Effects/Cargo/ping.ogg"), recipient);
            }
            else if (Exists(job.Crystal)) QueueDel(job.Crystal);
            if (TryComp<CryptoConverterComponent>(job.Machine, out var comp))
            {
                comp.Balance = job.Result.Balance; comp.Spot = job.Result.Spot; comp.Average = job.Result.Average;
                comp.Chance = job.Result.Chance; comp.Status = job.Result.Status; comp.NextAt = job.Result.NextAt;
                if (job.Result.Won) comp.Produced += Math.Max(1, job.Result.Crystals);
                comp.HourlyRate = job.Result.HourlyRate; comp.Level = job.Result.Level;
                comp.NextThreshold = job.Result.NextThreshold; comp.HoldRemaining = (int)(job.Result.HoldRemaining / 1000);
                comp.Busy = false; SendAll(job.Machine, comp);
            }
            _jobs.Remove(job.Request.Operation); QueueDel(job.Escrow);
        }
        catch (InvalidOperationException e) when (job.Result == null && e.Message is "wallet_locked" or "wallet_missing" or "character_changed" or "bad_credentials" or "operation_mismatch")
        {
            if (TryComp<CryptoConverterComponent>(job.Machine, out var comp))
            { comp.Busy = false; comp.WalletVersion = Guid.Empty; comp.Status = "login"; SendAll(job.Machine, comp); }
            _jobs.Remove(job.Request.Operation); QueueDel(job.Escrow); if (Exists(job.Crystal)) QueueDel(job.Crystal);
        }
        catch (Exception e)
        {
            job.RetryAt = Now + 10000;
            Log.Warning($"Crypto converter awaits receipt confirmation ({e.GetType().Name}).");
        }
        finally { job.Busy = false; }
    }

    private void SendAll(EntityUid uid, CryptoConverterComponent comp)
    {
        if (_viewers.TryGetValue(uid, out var actors)) foreach (var actor in actors.ToArray()) Send(uid, comp, actor);
    }

    private void Send(EntityUid uid, CryptoConverterComponent comp, EntityUid actor)
    {
        if (!CanUse(uid, actor)) return;
        _ui.ServerSendUiMessage(uid, CryptoConverterUiKey.Key, new CryptoConverterUpdate
        {
            Bound = comp.Address.Length > 0, Powered = Powered(uid), Busy = comp.Busy, CanControl = Controls(actor, comp),
            Address = comp.Address, Balance = Controls(actor, comp) ? (comp.Balance / (decimal)ExchangeMarket.UnitsPerCoin).ToString("0.###", CultureInfo.CurrentCulture) : "—",
            Spot = comp.Spot.ToString("N2", CultureInfo.CurrentCulture), Average = comp.Average.ToString("N2", CultureInfo.CurrentCulture),
            Chance = comp.Chance.ToString("P1", CultureInfo.CurrentCulture), Status = comp.Status,
            Remaining = (int)Math.Clamp((comp.NextAt - Now + 999) / 1000, 0, 86400),
            Asset = ExchangeMarket.Assets.Single(a => a.Id == comp.Asset).Symbol, Accent = comp.Accent,
            Reward = comp.Asset == "contrib" ? "FMC" : comp.Asset == "ideas" ? "MIC" : "TK",
            HourlyRate = comp.HourlyRate, Level = comp.Level, HoldRemaining = comp.HoldRemaining, NextThreshold = comp.NextThreshold.ToString("N2", CultureInfo.CurrentCulture),
            Coins = (int)(Policy().Units / ExchangeMarket.UnitsPerCoin), Produced = comp.Produced,
        }, actor);
    }
}
