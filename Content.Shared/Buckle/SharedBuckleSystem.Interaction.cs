using System.Linq;
using Content.Shared.Buckle.Components;
using Content.Shared.Climbing.Components;
using Content.Shared.DoAfter;
using Content.Shared.DragDrop;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Physics;
using Content.Shared.Verbs;
using Robust.Shared.Physics.Components;
using Robust.Shared.Utility;

namespace Content.Shared.Buckle;

// Partial class containing interaction & verb event handlers
public abstract partial class SharedBuckleSystem
{
    private void InitializeInteraction()
    {
        SubscribeLocalEvent<StrapComponent, GetVerbsEvent<InteractionVerb>>(AddStrapVerbs);
        SubscribeLocalEvent<StrapComponent, InteractHandEvent>(OnStrapInteractHand, before: [typeof(InteractionPopupSystem)]);
        SubscribeLocalEvent<StrapComponent, DragDropTargetEvent>(OnStrapDragDropTarget);
        SubscribeLocalEvent<StrapComponent, CanDropTargetEvent>(OnCanDropTarget);

        SubscribeLocalEvent<BuckleComponent, InteractHandEvent>(OnBuckleInteractHand, before: [typeof(InteractionPopupSystem)]);
        SubscribeLocalEvent<BuckleComponent, GetVerbsEvent<InteractionVerb>>(AddUnbuckleVerb);
    }

    private void OnCanDropTarget(EntityUid uid, StrapComponent component, ref CanDropTargetEvent args)
    {
        args.CanDrop = TryComp(args.Dragged, out BuckleComponent? buckle) &&
                       InBuckleRange(args.Dragged, uid, args.User, buckle.Range);
        args.Handled = true;
    }

    private void OnStrapDragDropTarget(EntityUid uid, StrapComponent component, ref DragDropTargetEvent args)
    {
        // Frontier: check handled
        if (args.Handled)
            return;
        // End Frontier

        if (!TryComp(args.Dragged, out BuckleComponent? buckle))
            return;

        if (args.Dragged == args.User)
        {
            args.Handled = TryBuckle(args.User, args.User, uid, buckle);
        }
        else
        {
            if (!InBuckleRange(args.Dragged, uid, args.User, buckle.Range))
                return;

            var doAfterArgs = new DoAfterArgs(EntityManager, args.User, component.BuckleDoafterTime, new BuckleDoAfterEvent(), args.Dragged, args.Dragged, uid)
            {
                BreakOnMove = true,
                BreakOnDamage = true,
                AttemptFrequency = AttemptFrequency.EveryTick
            };

            _doAfter.TryStartDoAfter(doAfterArgs);
        }
    }

    private bool InBuckleRange(EntityUid buckle, EntityUid strap, EntityUid? user, float range, bool popup = false)
    {
        const CollisionGroup interaction = SharedInteractionSystem.InRangeUnobstructedMask;
        var mask = interaction;
        if (TryComp(buckle, out PhysicsComponent? body))
            mask |= (CollisionGroup) body.CollisionMask & CollisionGroup.TableLayer;

        // Через стол можно дотянуться рукой, но при посадке туда переносится сам персонаж.
        // TableLayer совпадает с MidImpassable, на нём ещё и техника.
        bool Ignored(EntityUid entity) => entity == user ||
            (CompOrNull<ClimbableComponent>(entity)?.IsTable != true &&
             (Comp<PhysicsComponent>(entity).CollisionLayer & (int) interaction) == 0);

        return _interaction.InRangeUnobstructed(buckle, strap, range, mask, Ignored, popup);
    }

    private void OnStrapInteractHand(EntityUid uid, StrapComponent component, InteractHandEvent args)
    {
        if (args.Handled)
            return;

        if (!component.Enabled)
            return;

        if (!TryComp(args.User, out BuckleComponent? buckle))
            return;

        // Buckle self
        if (buckle.BuckledTo == null && component.BuckleOnInteractHand &&
            (component.BuckleSlotOffsets.Length != 0 || StrapHasSpace(uid, buckle, component)))
        {
            TryBuckle(args.User, args.User, uid, buckle, popup: true);
            args.Handled = true;
            return;
        }

        // Unbuckle self
        if (buckle.BuckledTo == uid && TryUnbuckle(args.User, args.User, buckle, popup: true))
        {
            args.Handled = true;
            return;
        }

        // Unbuckle others
        if (component.BuckledEntities.TryFirstOrNull(out var buckled) && TryUnbuckle(buckled.Value, args.User))
        {
            args.Handled = true;
            return;
        }

        // TODO BUCKLE add out bool for whether a pop-up was generated or not.
    }

    private void OnBuckleInteractHand(Entity<BuckleComponent> ent, ref InteractHandEvent args)
    {
        if (args.Handled)
            return;

        // Frontier: set handled to true only if you actually unbuckle something
        if (ent.Comp.BuckledTo != null)
        {
            args.Handled = TryUnbuckle(ent!, args.User, popup: true);
        }

        // TODO BUCKLE add out bool for whether a pop-up was generated or not.
        // args.Handled = true;
        // End Frontier: set handled to true only if you actually unbuckle something
    }

    private void AddStrapVerbs(EntityUid uid, StrapComponent component, GetVerbsEvent<InteractionVerb> args)
    {
        if (args.Hands == null || !args.CanAccess || !args.CanInteract || !component.Enabled)
            return;

        // Note that for whatever bloody reason, buckle component has its own interaction range. Additionally, this
        // range can be set per-component, so we have to check a modified InRangeUnobstructed for every verb.

        // Add unstrap verbs for every strapped entity.
        foreach (var entity in component.BuckledEntities)
        {
            var buckledComp = Comp<BuckleComponent>(entity);

            if (!_interaction.InRangeUnobstructed(args.User, args.Target, range: buckledComp.Range))
                continue;

            var verb = new InteractionVerb()
            {
                Act = () => TryUnbuckle(entity, args.User, buckleComp: buckledComp),
                Category = VerbCategory.Unbuckle,
                Text = entity == args.User
                    ? Loc.GetString("verb-self-target-pronoun")
                    : Identity.Name(entity, EntityManager)
            };

            // In the event that you have more than once entity with the same name strapped to the same object,
            // these two verbs will be identical according to Verb.CompareTo, and only one with actually be added to
            // the verb list. However this should rarely ever be a problem. If it ever is, it could be fixed by
            // appending an integer to verb.Text to distinguish the verbs.

            args.Verbs.Add(verb);
        }

        // Add a verb to buckle the user.
        if (TryComp<BuckleComponent>(args.User, out var buckle) &&
            buckle.BuckledTo != uid &&
            args.User != uid &&
            StrapHasSpace(uid, buckle, component) &&
            InBuckleRange(args.User, args.Target, args.User, buckle.Range))
        {
            InteractionVerb verb = new()
            {
                Act = () => TryBuckle(args.User, args.User, args.Target, buckle),
                Category = VerbCategory.Buckle,
                Text = Loc.GetString("verb-self-target-pronoun")
            };
            args.Verbs.Add(verb);
        }

        // If the user is currently holding/pulling an entity that can be buckled, add a verb for that.
        if (args.Using is { Valid: true } @using &&
            TryComp<BuckleComponent>(@using, out var usingBuckle) &&
            StrapHasSpace(uid, usingBuckle, component) &&
            InBuckleRange(@using, args.Target, args.User, usingBuckle.Range))
        {
            var isPlayer = _playerManager.TryGetSessionByEntity(@using, out var _);
            InteractionVerb verb = new()
            {
                Act = () => TryBuckle(@using, args.User, args.Target, usingBuckle),
                Category = VerbCategory.Buckle,
                Text = Identity.Name(@using, EntityManager),
                // just a held object, the user is probably just trying to sit down.
                // If the used entity is a person being pulled, prioritize this verb. Conversely, if it is
                Priority = isPlayer ? 1 : -1
            };

            args.Verbs.Add(verb);
        }
    }

    private void AddUnbuckleVerb(EntityUid uid, BuckleComponent component, GetVerbsEvent<InteractionVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !component.Buckled)
            return;

        InteractionVerb verb = new()
        {
            Act = () => TryUnbuckle(uid, args.User, buckleComp: component),
            Text = Loc.GetString("verb-categories-unbuckle"),
            Icon = new SpriteSpecifier.Texture(new("/Textures/Interface/VerbIcons/unbuckle.svg.192dpi.png"))
        };

        if (args.Target == args.User && args.Using == null)
        {
            // A user is left clicking themselves with an empty hand, while buckled.
            // It is very likely they are trying to unbuckle themselves.
            verb.Priority = 1;
        }

        args.Verbs.Add(verb);
    }

}
