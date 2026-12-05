using Content.Server.Medical;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared._Shitmed.Medical.Surgery.Steps;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Medical;
using Content.Shared.Mobs.Systems;
using Content.Shared._Shitmed.Medical.Surgery;

namespace Content.Server._DeepLagoon.Medical;

public sealed class DeepLagoonBrainResuscitationSystem : EntitySystem
{
    [Dependency] private DefibrillatorSystem _defib = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private MobStateSystem _mob = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DeepLagoonBrainResuscitationComponent, SurgeryValidEvent>(OnValid);
        SubscribeLocalEvent<DeepLagoonBrainResuscitationComponent, SurgeryStepEvent>(OnStep);
        SubscribeLocalEvent<DeepLagoonBrainResuscitationComponent, SurgeryStepCompleteCheckEvent>(OnCheck);
    }

    private bool ValidNeuralPart(EntityUid body, EntityUid part)
    {
        if (!TryComp<BodyPartComponent>(part, out var partComp) || partComp.Body != body
            || !_defib.CanBrainResuscitate(body))
            return false;
        foreach (var (id, organ) in _body.GetPartOrgans(part))
            if (organ.SlotId is ("brain" or "core") && organ.Body == body && organ.Enabled
                && organ.OrganIntegrity > 0 && !TerminatingOrDeleted(id))
                return true;
        return false;
    }

    private void OnValid(Entity<DeepLagoonBrainResuscitationComponent> ent, ref SurgeryValidEvent args)
    {
        if (!ValidNeuralPart(args.Body, args.Part))
            args.Cancelled = true;
    }

    private void OnStep(Entity<DeepLagoonBrainResuscitationComponent> ent, ref SurgeryStepEvent args)
    {
        if (!ValidNeuralPart(args.Body, args.Part))
            return;
        foreach (var tool in args.Tools)
        {
            if (!HasComp<DefibrillatorComponent>(tool) || !_defib.CanZap(tool, args.Body, args.User))
                continue;
            _defib.BrainResuscitate(tool, args.Body, args.User);
            return;
        }
    }

    private void OnCheck(Entity<DeepLagoonBrainResuscitationComponent> ent, ref SurgeryStepCompleteCheckEvent args)
    {
        if (_mob.IsDead(args.Body))
            args.Cancelled = true;
    }
}
