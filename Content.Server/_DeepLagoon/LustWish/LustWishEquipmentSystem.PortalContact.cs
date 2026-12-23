using System.Linq;
using Content.Shared._DeepLagoon.LustWish;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Systems;
using Device = Content.Server._DeepLagoon.LustWish.LustWishPortalDeviceComponent;

namespace Content.Server._DeepLagoon.LustWish;

public sealed partial class LustWishEquipmentSystem
{
    [Dependency] private SharedBodySystem _body = default!;

    // MOLOT portallight/attack: the HUD selects the contact point, while the two
    // device settings independently select the local and remote portal zones.
    private static (int Local, int Remote)? ContactStrength(string local, string remote) =>
        (local, remote) switch
        {
            ("penis", "penis") or ("anus", "anus") => (6, 6),
            ("penis", "vagina" or "anus") or ("vagina" or "anus", "penis") or ("vagina", "vagina") => (12, 12),
            ("penis", "mouth") or ("vagina", "anus") => (12, 6),
            ("penis", "urethra") => (12, 20),
            ("urethra", "penis") => (20, 12),
            ("anus", "vagina") or ("mouth", "penis") => (6, 12),
            ("vagina" or "anus", "mouth") => (12, 0),
            ("mouth", "mouth") => (0, 0),
            ("mouth", "vagina" or "anus") or ("hand" or "foot", "penis" or "vagina" or "anus") => (0, 12),
            ("hand" or "foot", "mouth") => (0, 6),
            _ => null,
        };

    private bool UsesPortalStrap(EntityUid target, string zone) =>
        zone is "penis" or "urethra" && !_arousal.HasFeature(target, "penis") && _panels.WearingStrap(target);

    private bool PortalZoneOpen(EntityUid target, string zone, EntityUid? throughItem = null)
    {
        if (zone == "mouth" && At(target, "mask") is { } mask && IsBriefs(mask))
            return true;

        var part = zone == "urethra" ? "penis" : zone;
        return _arousal.CanExposePart(target, part, requireFeature: zone != "anus" && !UsesPortalStrap(target, zone),
            throughItem: throughItem);
    }

    private string ContactZoneName(string zone) =>
        Loc.GetString("dl-studio-portal-zone", ("zone", zone));

    private void UseHandset(EntityUid user, EntityUid target, EntityUid uid, LustWishStudioComponent c)
    {
        if (c.Peer is not { } briefs || !PortalReady(uid, briefs) || Wearer(briefs) is not { } wearer)
        {
            _popup.PopupEntity(L("no-peer"), user, user);
            return;
        }

        var aim = CompOrNull<TargetingComponent>(user)?.Target ?? TargetBodyPart.Torso;
        var local = aim switch
        {
            TargetBodyPart.Torso or TargetBodyPart.Groin => Comp<Device>(uid).Target,
            TargetBodyPart.Head => "mouth",
            TargetBodyPart.LeftHand or TargetBodyPart.RightHand or TargetBodyPart.LeftArm or TargetBodyPart.RightArm => "hand",
            TargetBodyPart.LeftFoot or TargetBodyPart.RightFoot or TargetBodyPart.LeftLeg or TargetBodyPart.RightLeg => "foot",
            _ => null,
        };
        if (local == null)
            return;

        var limb = local is "hand" or "foot";
        var present = limb || local == "mouth"
            ? _body.GetBodyChildren(target).Any(p => _body.GetTargetBodyPart(p.Component) == aim)
            : AvailableTarget(target, local);
        if (!present || !limb && !PortalZoneOpen(target, local, briefs))
        {
            var reason = present ? "dl-studio-portal-covered" : "dl-studio-portal-missing";
            _popup.PopupEntity(Loc.GetString(reason, ("zone", ContactZoneName(local))), user, user);
            return;
        }

        var remote = Comp<Device>(briefs).Target;
        if (ContactStrength(local, remote) is not { } strength)
        {
            _popup.PopupEntity(Loc.GetString("dl-studio-portal-incompatible",
                ("local", ContactZoneName(local)), ("remote", ContactZoneName(remote))), user, user);
            return;
        }

        c.NextUse = _timing.CurTime + TimeSpan.FromSeconds(2);
        _panels.PlayToolContact(target, wearer, remote);
        var localStrap = UsesPortalStrap(target, local);
        var remoteStrap = UsesPortalStrap(wearer, remote);
        var localGain = localStrap ? 0 : strength.Local;
        var remoteGain = remoteStrap ? 0 : strength.Remote;
        if (wearer == target)
        {
            // One body may be on both sides. Apply the stronger response only once.
            PortalStimulate(briefs, target, wearer, Math.Max(localGain, remoteGain));
        }
        else
        {
            var exchange = !localStrap && !remoteStrap;
            PortalStimulate(briefs, target, wearer, remoteGain, exchange ? ContactDestination(remote, local) : null);
            if (localGain > 0)
                _arousal.AdjustArousal(wearer, target, localGain, bodyPart: local == "urethra" ? "penis" : local,
                    fluidDestination: exchange ? ContactDestination(local, remote) : null, throughItem: briefs);
        }

        var message = Loc.GetString("dl-studio-portal-contact",
            ("local", ContactZoneName(local)), ("remote", ContactZoneName(remote)));
        _popup.PopupEntity(message, user, user);
        if (target != user)
            _popup.PopupEntity(message, target, target);
        if (wearer != user && wearer != target)
            _popup.PopupEntity(message, wearer, wearer);
    }

    private static string ContactDestination(string source, string destination) => (source, destination) switch
    {
        ("penis", "vagina" or "anus" or "mouth" or "urethra") or ("vagina", "mouth") => destination,
        _ => "surface",
    };
}
