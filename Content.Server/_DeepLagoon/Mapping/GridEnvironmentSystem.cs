using Content.Server.Atmos.EntitySystems;
using Content.Server.Gravity;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared._DeepLagoon.Mapping;
using Content.Shared.Gravity;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._DeepLagoon.Mapping;

public sealed partial class GridEnvironmentSystem : EntitySystem
{
    [Dependency] private PowerReceiverSystem _power = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private GravitySystem _gravity = default!;
    private float _elapsed;
    private const int MaxPowerTargets = 16_384;
    private readonly List<EntityUid> _powerWalk = new();
    private readonly HashSet<EntityUid> _powerSeen = new();
    private bool _refreshingPower;
    private bool _powerRequested;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesBefore.Add(typeof(AtmosphereSystem));
        EntityManager.ComponentRemoved += OnDeviceRemoved;
        SubscribeLocalEvent<GridEnvironmentComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<GridEnvironmentComponent, EntParentChangedMessage>(OnParentChanged, after: new[] { typeof(AtmosphereSystem) });
        SubscribeLocalEvent<TileChangedEvent>(OnTilesChanged, after: new[] { typeof(AtmosphereSystem) });
    }

    private void OnMapInit(Entity<GridEnvironmentComponent> grid, ref MapInitEvent args) => RefreshGrid(grid, grid.Comp);
    private void OnParentChanged(Entity<GridEnvironmentComponent> grid, ref EntParentChangedMessage args) => RefreshGrid(grid, grid.Comp);

    private void OnTilesChanged(ref TileChangedEvent args)
    {
        if (TryComp<GridEnvironmentComponent>(args.Entity.Owner, out var environment) && environment.SafeAtmosphere)
            _atmos.SetSafeGridAtmosphere(args.Entity.Owner);
    }

    public void RefreshGrid(EntityUid uid, GridEnvironmentComponent environment)
    {
        if (TerminatingOrDeleted(uid) || !HasComp<MapGridComponent>(uid)) return;
        RefreshGridState(uid, environment);
        RefreshPower();
    }

    private void RefreshGridState(EntityUid uid, GridEnvironmentComponent environment)
    {
        if (environment.SafeAtmosphere) _atmos.SetSafeGridAtmosphere(uid);
        var gravity = EnsureComp<GravityComponent>(uid);
        var previous = gravity.Enabled;
        if (environment.ForceGravity)
        {
            if (!environment.GravityCaptured)
            {
                environment.OriginalGravityEnabled = gravity.Enabled;
                environment.OriginalGravityInherent = gravity.Inherent;
                environment.GravityCaptured = true;
            }
            gravity.Enabled = gravity.Inherent = true;
        }
        else if (environment.GravityCaptured)
        {
            gravity.Enabled = environment.OriginalGravityEnabled;
            gravity.Inherent = environment.OriginalGravityInherent;
            environment.GravityCaptured = false;
            _gravity.RefreshGravity(uid, gravity);
        }
        if (previous != gravity.Enabled)
        {
            var changed = new GravityChangedEvent(uid, gravity.Enabled);
            RaiseLocalEvent(uid, ref changed, true);
        }
        Dirty(uid, gravity);
    }

    public override void Shutdown()
    {
        EntityManager.ComponentRemoved -= OnDeviceRemoved;
        base.Shutdown();
    }

    // A replacement device has its own initial settings, even when it uses
    // the same entity as the removed one. Never apply the old snapshot to it.
    // The power systems own both directed ComponentRemove subscriptions.
    private void OnDeviceRemoved(RemovedComponentEventArgs args)
    {
        if (args.Meta.EntityLifeStage >= EntityLifeStage.Terminating)
            return;

        if (args.BaseArgs.Component is ApcPowerReceiverComponent)
            RemComp<GridPowerOverrideComponent>(args.BaseArgs.Owner);
        else if (args.BaseArgs.Component is PowerConsumerComponent)
            RemComp<GridConsumerOverrideComponent>(args.BaseArgs.Owner);
    }

    public void RefreshPower()
    {
        // Adding a snapshot and dirtying a receiver can both run callbacks.
        // Coalesce nested requests and bound synchronous work even if a
        // callback continually changes a device. Carry any remainder one tick.
        _powerRequested = true;
        if (_refreshingPower)
            return;

        _refreshingPower = true;
        try
        {
            for (var pass = 0; _powerRequested && pass < 2; pass++)
            {
                _powerRequested = false;
                RefreshPowerPass();
            }
        }
        finally
        {
            _refreshingPower = false;
            _powerWalk.Clear();
            _powerSeen.Clear();
        }
    }

    private void RefreshPowerPass()
    {
        _powerWalk.Clear();
        _powerSeen.Clear();
        var apcs = GetEntityQuery<ApcPowerReceiverComponent>();
        if (!CollectPowerTargets())
        {
            // A large hierarchy can contain far more objects than devices.
            // Fall back to the device IDs, without mutating either component
            // dictionary during enumeration or processing dual devices twice.
            _powerWalk.Clear();
            var receivers = AllEntityQuery<ApcPowerReceiverComponent>();
            while (receivers.MoveNext(out var uid, out _))
                _powerWalk.Add(uid);
            var consumers = AllEntityQuery<PowerConsumerComponent>();
            while (consumers.MoveNext(out var uid, out _))
                if (!apcs.HasComp(uid))
                    _powerWalk.Add(uid);
        }

        // Snapshot IDs only. Resolve live state again after earlier callbacks.
        var transforms = GetEntityQuery<TransformComponent>();
        var loads = GetEntityQuery<PowerConsumerComponent>();
        foreach (var uid in _powerWalk)
        {
            if (apcs.TryComp(uid, out var receiver) && transforms.TryComp(uid, out var transform))
                RefreshReceiver(uid, receiver, transform);
            if (loads.TryComp(uid, out var consumer) && transforms.TryComp(uid, out transform))
                RefreshConsumer(uid, consumer, transform);
        }
    }

    private bool CollectPowerTargets()
    {
        var grids = AllEntityQuery<GridEnvironmentComponent, MapGridComponent>();
        while (grids.MoveNext(out var uid, out var environment, out _))
        {
            if (environment.AlwaysPowered && !TerminatingOrDeleted(uid) && !Collect(uid))
                return false;
        }

        // Walk nested storage as well as direct children, including paused
        // grids. No component is mutated while a child iterator is live.
        var transforms = GetEntityQuery<TransformComponent>();
        for (var i = 0; i < _powerWalk.Count; i++)
        {
            if (!transforms.TryComp(_powerWalk[i], out var transform))
                continue;
            var children = transform.ChildEnumerator;
            while (children.MoveNext(out var child))
                if (!Collect(child))
                    return false;
        }

        // Devices can leave a grid inside a container, or their old grid can
        // lose GridEnvironment altogether. Restore the serialized originals.
        var receivers = AllEntityQuery<GridPowerOverrideComponent>();
        while (receivers.MoveNext(out var uid, out _))
            if (!Collect(uid))
                return false;
        var consumers = AllEntityQuery<GridConsumerOverrideComponent>();
        while (consumers.MoveNext(out var uid, out _))
            if (!Collect(uid))
                return false;
        return true;
    }

    private bool Collect(EntityUid uid)
    {
        if (!_powerSeen.Add(uid))
            return true;
        if (_powerWalk.Count >= MaxPowerTargets)
            return false;
        _powerWalk.Add(uid);
        return true;
    }

    private void RefreshReceiver(EntityUid uid, ApcPowerReceiverComponent receiver, TransformComponent transform)
    {
        var bypass = TryComp<GridEnvironmentComponent>(transform.GridUid, out var environment) && environment.AlwaysPowered;
        TryComp<GridPowerOverrideComponent>(uid, out var original);
        if (!bypass && original == null) return;
        if (TerminatingOrDeleted(uid) || transform.GridUid is { } grid && TerminatingOrDeleted(grid)) return;
        if (bypass)
        {
            if (original == null)
                AddComp(uid, new GridPowerOverrideComponent { OriginalNeedsPower = receiver.NeedsPower, OriginalPowerDisabled = receiver.PowerDisabled });
            _power.SetNeedsPower(uid, false, receiver);
            _power.SetPowerDisabled(uid, false, receiver);
        }
        else if (original != null)
        {
            _power.SetNeedsPower(uid, original.OriginalNeedsPower, receiver);
            _power.SetPowerDisabled(uid, original.OriginalPowerDisabled, receiver);
            RemComp<GridPowerOverrideComponent>(uid);
        }
    }

    private void RefreshConsumer(EntityUid uid, PowerConsumerComponent consumer, TransformComponent transform)
    {
        var bypass = TryComp<GridEnvironmentComponent>(transform.GridUid, out var environment) && environment.AlwaysPowered;
        TryComp<GridConsumerOverrideComponent>(uid, out var original);
        if (!bypass && original == null) return;
        if (TerminatingOrDeleted(uid) || transform.GridUid is { } grid && TerminatingOrDeleted(grid)) return;
        if (bypass)
        {
            if (original == null)
                AddComp(uid, new GridConsumerOverrideComponent { OriginalBypass = consumer.PowerBypass, OriginalNetworkEnabled = consumer.NetworkLoad.Enabled });
            consumer.PowerBypass = true;
            consumer.NetworkLoad.Enabled = false;
        }
        else if (original != null)
        {
            consumer.PowerBypass = original.OriginalBypass;
            consumer.NetworkLoad.Enabled = original.OriginalNetworkEnabled;
            RemComp<GridConsumerOverrideComponent>(uid);
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _elapsed += frameTime;
        if (_elapsed < 1)
        {
            if (_powerRequested)
                RefreshPower();
            return;
        }
        _elapsed = 0;
        var grids = AllEntityQuery<GridEnvironmentComponent, MapGridComponent>();
        while (grids.MoveNext(out var uid, out var environment, out _))
        {
            if (TerminatingOrDeleted(uid)) continue;
            if (environment.ForceGravity && (!TryComp<GravityComponent>(uid, out var gravity) || !gravity.Enabled || !gravity.Inherent))
                RefreshGridState(uid, environment);
            else if (environment.SafeAtmosphere)
                _atmos.SetSafeGridAtmosphere(uid);
        }
        RefreshPower();
    }
}
