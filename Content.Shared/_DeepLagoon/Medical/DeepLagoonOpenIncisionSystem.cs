using Content.Shared._Shitmed.Medical.Surgery.Steps.Parts;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared._DeepLagoon.Medical;

public sealed class DeepLagoonOpenIncisionSystem : EntitySystem
{
    private const float SlowdownPerIncision = 0.05f;
    private static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(5);

    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DeepLagoonOpenIncisionsComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);

        if (!_net.IsServer)
            return;

        SubscribeLocalEvent<IncisionOpenComponent, ComponentStartup>(OnIncisionOpened);
        SubscribeLocalEvent<IncisionOpenComponent, ComponentShutdown>(OnIncisionClosed);
        SubscribeLocalEvent<DeepLagoonOpenIncisionsComponent, MoveEvent>(OnMove);
    }

    private void OnIncisionOpened(Entity<IncisionOpenComponent> incision, ref ComponentStartup args)
    {
        if (TryComp<BodyPartComponent>(incision, out var part) && part.Body is { } body)
            RefreshOpenIncisions(body);
    }

    private void OnIncisionClosed(Entity<IncisionOpenComponent> incision, ref ComponentShutdown args)
    {
        if (TryComp<BodyPartComponent>(incision, out var part) && part.Body is { } body)
            RefreshOpenIncisions(body, incision);
    }

    public void RefreshOpenIncisions(EntityUid body, EntityUid? closingIncision = null)
    {
        if (!_net.IsServer || TerminatingOrDeleted(body))
            return;

        var count = 0;
        foreach (var (part, _) in _body.GetBodyChildren(body))
        {
            if (part != closingIncision && !TerminatingOrDeleted(part) && HasComp<IncisionOpenComponent>(part))
                count++;
        }

        TryComp<DeepLagoonOpenIncisionsComponent>(body, out var incisions);
        if (count == (incisions?.Count ?? 0))
            return;

        if (count == 0)
        {
            RemComp<DeepLagoonOpenIncisionsComponent>(body);
        }
        else
        {
            incisions ??= EnsureComp<DeepLagoonOpenIncisionsComponent>(body);
            incisions.Count = count;
            Dirty(body, incisions);
        }

        _movement.RefreshMovementSpeedModifiers(body);
    }

    private void OnRefreshSpeed(Entity<DeepLagoonOpenIncisionsComponent> incisions, ref RefreshMovementSpeedModifiersEvent args)
    {
        args.ModifySpeed(MathF.Max(0f, 1f - SlowdownPerIncision * incisions.Comp.Count));
    }

    private void OnMove(Entity<DeepLagoonOpenIncisionsComponent> incisions, ref MoveEvent args)
    {
        if (_timing.CurTime < incisions.Comp.NextWarning || args.OnlyRotation || args.ParentChanged
            || !TryComp<InputMoverComponent>(incisions, out var mover) || !mover.CanMove
            || (SharedMoverController.GetNormalizedMovement(mover.HeldMoveButtons) & MoveButtons.AnyDirection) == MoveButtons.None)
            return;

        incisions.Comp.NextWarning = _timing.CurTime + WarningInterval;
        _popup.PopupEntity(Loc.GetString("dl-surgery-open-incision-pain"), incisions, incisions, PopupType.MediumCaution);
    }
}
