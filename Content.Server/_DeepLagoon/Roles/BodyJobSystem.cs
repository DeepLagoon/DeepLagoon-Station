using Content.Server._NF.Bank;
using Content.Server._NF.CryoSleep;
using Content.Server.Ghost;
using Content.Shared.Ghost;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.Roles;

/// <summary>Retains the body's last server job across replacement minds after respawn/observe.</summary>
public sealed partial class BodyJobSystem : EntitySystem
{
    [Dependency] private SharedJobSystem _jobs = default!;
    [Dependency] private SharedRoleSystem _roles = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize()
    {
        base.Initialize();
        // IsOwnBody already requires BankCharacter; using it also avoids RespawnSystem's MindContainer subscription.
        SubscribeLocalEvent<BankCharacterComponent, MindRemovedMessage>(OnMindRemoved);
        SubscribeLocalEvent<MindContainerComponent, MindAddedMessage>(OnMindAdded);
    }

    private bool IsOwnBody(EntityUid body, MindComponent mind) =>
        !HasComp<GhostComponent>(body) && mind.UserId is { } user &&
        TryComp<BankCharacterComponent>(body, out var owner) && owner.User == user.UserId;

    private void OnMindRemoved(EntityUid uid, BankCharacterComponent component, MindRemovedMessage args)
    {
        if (TerminatingOrDeleted(uid) || !IsOwnBody(uid, args.Mind.Comp) ||
            !_jobs.MindTryGetJobId(args.Mind.Owner, out var job) || !_prototypes.TryIndex(job, out _))
            return;

        // Replacing an existing JobRole can change the mind without RoleAddedEvent.
        // Capture the current job before WipeMind clears the user's ownership.
        EnsureComp<PlayerJobComponent>(uid).JobPrototype = job;
    }

    private void OnMindAdded(EntityUid uid, MindContainerComponent component, MindAddedMessage args)
    {
        if (!IsOwnBody(uid, args.Mind.Comp) || !TryComp<PlayerJobComponent>(uid, out var stored) ||
            !_prototypes.TryIndex(stored.JobPrototype, out var job))
            return;

        if (!_jobs.MindHasJobWithId(args.Mind.Owner, job.ID))
        {
            // A real role transition also refreshes role tracking and UI when replacing
            // another character's job. Other mind roles (including antags) stay intact.
            _roles.MindRemoveRole<JobRoleComponent>(args.Mind.Owner);
            _roles.MindAddJobRole(args.Mind.Owner, silent: true, jobPrototype: job.ID);
        }

        _roles.MindRemoveRole<ObserverRoleComponent>(args.Mind.Owner);
    }
}
