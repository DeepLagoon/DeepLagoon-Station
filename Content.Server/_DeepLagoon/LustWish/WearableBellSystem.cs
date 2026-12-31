using Content.Shared.ActionBlocker;
using Content.Shared.Clothing;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Movement.Events;
using Content.Shared.Verbs;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Random;

namespace Content.Server._DeepLagoon.LustWish;

public enum BellSound
{
    BlueMoon,
    Short,
    Classic,
    Silent,
}

[RegisterComponent]
public sealed partial class WearableBellComponent : Component
{
    [DataField] public BellSound Sound = BellSound.BlueMoon;
    public EntityUid? Wearer;
}

[RegisterComponent, UnsavedComponent]
public sealed partial class BellWearerComponent : Component
{
    public readonly HashSet<EntityUid> Bells = new();
    public int StepsRemaining;
}

/// <summary>All equipped bells share one cadence. The normal footstep sound still plays.</summary>
public sealed partial class WearableBellSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private IRobustRandom _random = default!;

    private static readonly AudioParams RingParams = AudioParams.Default.WithVolume(-5f);
    private static readonly Dictionary<BellSound, (string Label, SoundSpecifier? Sound)> Sounds = new()
    {
        [BellSound.BlueMoon] = ("dl-bell-sound-1", new SoundCollectionSpecifier("DLBlueMoonCollarBells")),
        [BellSound.Short] = ("dl-bell-sound-2", new SoundPathSpecifier("/Audio/_DeepLagoon/LustWish/bell_little_shake_short.ogg")),
        [BellSound.Classic] = ("dl-bell-sound-3", new SoundCollectionSpecifier("FootstepBells")),
        [BellSound.Silent] = ("dl-bell-sound-silent", null),
    };

    public override void Initialize()
    {
        SubscribeLocalEvent<WearableBellComponent, GetVerbsEvent<Verb>>(OnSoundVerbs);
        SubscribeLocalEvent<WearableBellComponent, ClothingGotEquippedEvent>(OnEquip);
        SubscribeLocalEvent<WearableBellComponent, ClothingGotUnequippedEvent>(OnUnequip);
        SubscribeLocalEvent<WearableBellComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<BellWearerComponent, FootstepTakenEvent>(OnStep);
    }

    private void OnSoundVerbs(EntityUid uid, WearableBellComponent bell, GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        bool OwnsBell() => bell.Wearer == user || _hands.IsHolding(user, uid, out _);
        if (!args.CanAccess || !args.CanInteract || !OwnsBell())
            return;

        var category = new VerbCategory("dl-bell-sound", null);
        foreach (var (choice, option) in Sounds)
        {
            var name = Loc.GetString(option.Label);
            args.Verbs.Add(new Verb
            {
                Category = category,
                Priority = -(int) choice,
                Text = bell.Sound == choice ? Loc.GetString("dl-bell-sound-selected", ("name", name)) : name,
                Act = () =>
                {
                    if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(user) || !OwnsBell() ||
                        !_blocker.CanInteract(user, uid))
                        return;

                    bell.Sound = choice;
                    if (option.Sound != null)
                        _audio.PlayEntity(option.Sound, user, user, RingParams);
                },
            });
        }
    }

    private void OnEquip(Entity<WearableBellComponent> bell, ref ClothingGotEquippedEvent args)
    {
        bell.Comp.Wearer = args.Wearer;
        var wearer = EnsureComp<BellWearerComponent>(args.Wearer);
        if (wearer.Bells.Add(bell.Owner) && wearer.Bells.Count == 1)
            wearer.StepsRemaining = _random.Next(3, 6);
    }

    private void OnUnequip(Entity<WearableBellComponent> bell, ref ClothingGotUnequippedEvent args) => Detach(bell);

    private void OnShutdown(Entity<WearableBellComponent> bell, ref ComponentShutdown args) => Detach(bell);

    private void Detach(Entity<WearableBellComponent> bell)
    {
        if (bell.Comp.Wearer is not { } uid)
            return;
        bell.Comp.Wearer = null;
        if (TryComp<BellWearerComponent>(uid, out var wearer) && wearer.Bells.Remove(bell.Owner) && wearer.Bells.Count == 0)
            RemCompDeferred<BellWearerComponent>(uid);
    }

    private void OnStep(Entity<BellWearerComponent> wearer, ref FootstepTakenEvent args)
    {
        if (wearer.Comp.Bells.Count == 0 || --wearer.Comp.StepsRemaining > 0)
            return;
        wearer.Comp.StepsRemaining = _random.Next(3, 6);

        // Sample once per audible collar, even when two collars share the same sound.
        SoundSpecifier? ring = null;
        var count = 0;
        foreach (var uid in wearer.Comp.Bells)
        {
            if (!TryComp<WearableBellComponent>(uid, out var bell) || bell.Wearer != wearer.Owner ||
                Sounds[bell.Sound].Sound is not { } sound)
                continue;

            if (++count == 1 || _random.Next(count) == 0)
                ring = sound;
        }

        if (ring != null)
            _audio.PlayPvs(ring, wearer.Owner, RingParams);
    }
}
