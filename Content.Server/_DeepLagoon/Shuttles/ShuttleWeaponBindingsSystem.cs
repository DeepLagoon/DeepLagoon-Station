using System.Linq;
using Content.Shared._DeepLagoon.Shuttles;
using Content.Server.Shuttles.Components;
using Content.Server._Mono.FireControl;
using Content.Shared._Mono.FireControl;
using Content.Shared.Shuttles.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.Shuttles;

/// <summary>Saved with the grid: separate bindings for every account and physical weapon.</summary>
[RegisterComponent]
public sealed partial class ShuttleWeaponBindingsComponent : Component
{
    [DataField] public Dictionary<Guid, Dictionary<Guid, string>> Players = new();
}

[RegisterComponent]
public sealed partial class ShuttleWeaponIdentityComponent : Component
{
    [DataField] public Guid Identity;
}

public sealed class ShuttleWeaponBindingsSystem : EntitySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        Subs.BuiEvents<ShuttleConsoleComponent>(ShuttleConsoleUiKey.Key, subs =>
            subs.Event<ShuttleWeaponBindingMessage>(OnBindings));
    }

    private void OnBindings(Entity<ShuttleConsoleComponent> ent, ref ShuttleWeaponBindingMessage args)
    {
        if (!_ui.IsUiOpen(ent.Owner, ShuttleConsoleUiKey.Key, args.Actor)
            || !TryComp<ActorComponent>(args.Actor, out var actor)
            || Transform(ent).GridUid is not { } grid
            || !TryComp<FireControlConsoleComponent>(ent, out var console)
            || console.ConnectedServer is not { } serverId
            || !TryComp<FireControlServerComponent>(serverId, out var server)
            || server.ConnectedGrid != grid || !server.Consoles.Contains(ent))
            return;

        var storage = EnsureComp<ShuttleWeaponBindingsComponent>(grid);
        var player = actor.PlayerSession.UserId.UserId;
        if (!storage.Players.TryGetValue(player, out var bindings))
            storage.Players[player] = bindings = new();

        if (args.Weapon is { } requested)
        {
            if (args.Key == null || args.Key.Length > 32 || !args.Key.All(char.IsAsciiLetterOrDigit)) return;
            var weapon = server.Controlled.FirstOrDefault(id => !TerminatingOrDeleted(id) && GetNetEntity(id) == requested);
            if (!server.Controlled.Contains(weapon) || Transform(weapon).GridUid != grid) return;
            var identity = Identity(weapon);
            if (args.Key.Length == 0) bindings.Remove(identity);
            else if (bindings.Count < 4096 || bindings.ContainsKey(identity)) bindings[identity] = args.Key;
        }

        var response = new Dictionary<NetEntity, string>();
        foreach (var weapon in server.Controlled)
        {
            if (TerminatingOrDeleted(weapon) || Transform(weapon).GridUid != grid) continue;
            if (bindings.TryGetValue(Identity(weapon), out var key)) response[GetNetEntity(weapon)] = key;
        }
        _ui.ServerSendUiMessage(ent.Owner, ShuttleConsoleUiKey.Key, new ShuttleWeaponBindingsMessage(response), args.Actor);
    }

    private Guid Identity(EntityUid weapon)
    {
        var identity = EnsureComp<ShuttleWeaponIdentityComponent>(weapon);
        if (identity.Identity == Guid.Empty) identity.Identity = Guid.NewGuid();
        return identity.Identity;
    }
}
