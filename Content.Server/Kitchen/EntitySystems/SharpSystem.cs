using Content.Server.Body.Systems;
using Content.Server.Kitchen.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Nutrition.Components;
using Content.Server.Spawners;
using Content.Shared.Body.Components;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Content.Shared.Interaction;
using Content.Shared.Kitchen.Components;
using Content.Shared.Nutrition.Components;
using Content.Shared.Popups;
using Content.Shared.Storage;
using Content.Shared.Verbs;
using Content.Shared.Destructible;
using Content.Shared.DoAfter;
using Content.Shared.Hands.Components;
using Content.Shared.Kitchen;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Robust.Server.Containers;
using Robust.Server.GameObjects;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server.Kitchen.EntitySystems;

public sealed partial class SharpSystem : EntitySystem
{
    [Dependency] private BodySystem _bodySystem = default!;
    [Dependency] private FoodFreshnessSystem _freshness = default!;
    [Dependency] private SharedDestructibleSystem _destructibleSystem = default!;
    [Dependency] private SharedDoAfterSystem _doAfterSystem = default!;
    [Dependency] private SharedPopupSystem _popupSystem = default!;
    [Dependency] private ContainerSystem _containerSystem = default!;
    [Dependency] private MobStateSystem _mobStateSystem = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private IRobustRandom _robustRandom = default!;
    [Dependency] private ISharedAdminLogManager _adminLogger = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SharpComponent, AfterInteractEvent>(OnAfterInteract, before: [typeof(UtensilSystem)]);
        SubscribeLocalEvent<SharpComponent, SharpDoAfterEvent>(OnDoAfter);

        SubscribeLocalEvent<ButcherableComponent, GetVerbsEvent<InteractionVerb>>(OnGetInteractionVerbs);
    }

    private void OnAfterInteract(EntityUid uid, SharpComponent component, AfterInteractEvent args)
    {
        if (args.Handled || args.Target is null || !args.CanReach)
            return;

        if (TryStartButcherDoafter(uid, args.Target.Value, args.User))
            args.Handled = true;
    }

    private bool TryStartButcherDoafter(EntityUid knife, EntityUid target, EntityUid user)
    {
        if (!TryComp<ButcherableComponent>(target, out var butcher) || !_freshness.CanUseIngredient(target))
            return false;

        if (!TryComp<SharpComponent>(knife, out var sharp))
            return false;

        if (TryComp<MobStateComponent>(target, out var mobState) && !_mobStateSystem.IsDead(target, mobState))
            return false;

        if (butcher.Type != ButcheringType.Knife && target != user)
        {
            _popupSystem.PopupEntity(Loc.GetString("butcherable-different-tool", ("target", target)), knife, user);
            return false;
        }

        if (!sharp.Butchering.Add(target))
            return false;

        // if the user isn't the entity with the sharp component,
        // they will need to be holding something with their hands, so we set needHand to true
        // so that the doafter can be interrupted if they drop the item in their hands
        var needHand = user != knife;

        var doAfter =
            new DoAfterArgs(EntityManager, user, sharp.ButcherDelayModifier * butcher.ButcherDelay, new SharpDoAfterEvent(), knife, target: target, used: knife)
            {
                BreakOnDamage = true,
                BreakOnMove = true,
                NeedHand = needHand,
            };
        _doAfterSystem.TryStartDoAfter(doAfter);
        return true;
    }

    private void OnDoAfter(EntityUid uid, SharpComponent component, DoAfterEvent args)
    {
        if (args.Handled || args.Args.Target is not { } target)
            return;

        component.Butchering.Remove(target);
        // Destruction is deferred, so another tool can finish before the target is deleted.
        if (args.Cancelled || EntityManager.IsQueuedForDeletion(target) || !TryComp<ButcherableComponent>(target, out var butcher) ||
            !_freshness.CanUseIngredient(target))
            return;

        if (_containerSystem.IsEntityInContainer(target))
        {
            args.Handled = true;
            return;
        }

        // Cutting industrial plates/boules processes one unit, leaving the rest intact.
        var industrialStack = HasComp<Content.Server._DeepLagoon.Economy.IndustrialPartStackComponent>(target)
            && TryComp<Content.Shared.Stacks.StackComponent>(target, out var partStack) && partStack.Count > 1;
        if (industrialStack)
        {
            var split = EntityManager.System<Content.Server.Stack.StackSystem>().Split(target, 1, Transform(target).Coordinates);
            if (split is not { } unit)
                return;
            target = unit;
        }

        var spawnEntities = EntitySpawnCollection.GetSpawns(butcher.SpawnedEntities, _robustRandom);
        var coords = _transform.GetMapCoordinates(target);
        EntityUid popupEnt = default!;
        List<EntityUid>? foodParts = butcher.SplitFoodSolution ? new() : null;
        foreach (var proto in spawnEntities)
        {
            // distribute the spawned items randomly in a small radius around the origin
            popupEnt = Spawn(proto, coords.Offset(_robustRandom.NextVector2(0.25f)));
            foodParts?.Add(popupEnt);
            // Butcherable also cuts bread buns, etc. Do not treat mobs,
            // industrial stacks or non-food byproducts as fresh slices.
            if (HasComp<FoodComponent>(target) && !HasComp<MobStateComponent>(target))
                _freshness.StartSlicedFood(target, popupEnt);
            var product = new EntityProductSpawnedEvent(popupEnt);
            RaiseLocalEvent(target, ref product);
            EntityManager.System<Content.Server.Salvage.ExpeditionSalvageSystem>().ProtectButcherProduct(target, popupEnt);
            if (HasComp<Content.Server._DeepLagoon.Economy.IndustrialPartStackComponent>(popupEnt))
                EntityManager.System<Content.Server.Stack.StackSystem>().TryMergeToContacts(popupEnt);
        }

        if (foodParts is { Count: > 0 })
            EntityManager.System<FoodProcessChemistrySystem>().DivideFoodAcrossParts(target, foodParts);

        var hasBody = TryComp<BodyComponent>(target, out var body);

        // only show a big popup when butchering living things.
        var popupType = PopupType.Small;
        if (hasBody)
            popupType = PopupType.LargeCaution;

        _popupSystem.PopupEntity(Loc.GetString("butcherable-knife-butchered-success", ("target", target), ("knife", uid)),
            popupEnt, args.Args.User, popupType);

        if (hasBody)
            _bodySystem.GibBody(target, body: body);

        _destructibleSystem.DestroyEntity(target);

        args.Handled = true;

        _adminLogger.Add(LogType.Gib,
            $"{ToPrettyString(args.User):user} " +
            $"has butchered {ToPrettyString(args.Target):target} " +
            $"with {ToPrettyString(args.Used):knife}");
    }

    private void OnGetInteractionVerbs(EntityUid uid, ButcherableComponent component, GetVerbsEvent<InteractionVerb> args)
    {
        if (component.Type != ButcheringType.Knife || !args.CanAccess || !args.CanInteract)
            return;

        // if the user has no hands, don't show them the verb if they have no SharpComponent either
        if (!TryComp<SharpComponent>(args.User, out var userSharpComp) && args.Hands == null)
            return;

        var disabled = false;
        string? message = null;

        // if the user has hands
        // and the item they're holding doesn't have the SharpComponent
        // disable the verb
        if (!TryComp<SharpComponent>(args.Using, out var usingSharpComp) && args.Hands != null)
        {
            disabled = true;
            message = Loc.GetString("butcherable-need-knife",
                ("target", uid));
        }
        else if (_containerSystem.IsEntityInContainer(uid))
        {
            disabled = true;
            message = Loc.GetString("butcherable-not-in-container",
                ("target", uid));
        }
        else if (TryComp<MobStateComponent>(uid, out var state) && !_mobStateSystem.IsDead(uid, state))
        {
            disabled = true;
            message = Loc.GetString("butcherable-mob-isnt-dead");
        }

        // set the object doing the butchering to the item in the user's hands or to the user themselves
        // if either has the SharpComponent
        EntityUid sharpObject = default;
        if (usingSharpComp != null)
            sharpObject = args.Using!.Value;
        else if (userSharpComp != null)
            sharpObject = args.User;

        InteractionVerb verb = new()
        {
            Act = () =>
            {
                if (!disabled)
                    TryStartButcherDoafter(sharpObject, args.Target, args.User);
            },
            Message = message,
            Disabled = disabled,
            Icon = new SpriteSpecifier.Texture(new ("/Textures/Interface/VerbIcons/cutlery.svg.192dpi.png")),
            Text = Loc.GetString("butcherable-verb-name"),
        };

        args.Verbs.Add(verb);
    }
}
