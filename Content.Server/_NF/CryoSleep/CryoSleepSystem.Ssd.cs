
using Content.Shared.Ghost;
using Content.Shared.Mind;
using Content.Shared._NF.CCVar;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Server._NF.CryoSleep;

public sealed partial class CryoSleepSystem
{
    private readonly Dictionary<EntityUid, EntityUid> _bodyMinds = new();

    private void RememberBodyMind(EntityUid body)
    {
        if (_mind.TryGetMind(body, out var mindId, out _))
            _bodyMinds[body] = mindId;
    }

    private bool CanReturnToSsd(
        EntityUid body,
        NetUserId user,
        out EntityUid mindId)
    {
        mindId = default;

        if (TerminatingOrDeleted(body) ||
            !_mobSystem.IsAlive(body) ||
            HasComp<ActorComponent>(body) ||
            HasComp<GhostComponent>(body))
            return false;

        var map = Transform(body).MapUid;

        if (map == null || map == _storageMap)
            return false;

        if (!_bodyCharacters.TryGetValue(body, out var info) ||
            info.User != user)
            return false;

        if (!_mind.TryGetMind(body, out mindId, out var mind))
        {
            if (!_bodyMinds.TryGetValue(body, out mindId) ||
                !TryComp<MindComponent>(mindId, out mind))
                return false;
        }

        if (mind.UserId != null && mind.UserId != user)
            return false;

        if (mind.OriginalOwnerUserId != null &&
            mind.OriginalOwnerUserId != user)
            return false;

        if (mind.OwnedEntity is { } owned &&
            owned != body &&
            !HasComp<GhostComponent>(owned))
            return false;

        if (mind.VisitingEntity is { } visiting &&
            !HasComp<GhostComponent>(visiting))
            return false;

        return true;
    }

    private void AddSsdCharacters(
        NetUserId user,
        CryoCharacterListResponse response)
    {
        foreach (var (body, info) in _bodyCharacters)
        {
            if (info.User != user ||
                !CanReturnToSsd(body, user, out _))
                continue;

            response.Characters.Add(new CryoCharacterEntry
            {
                Id = info.Id,
                Name = MetaData(body).EntityName,
                IsSsd = true
            });
        }
    }

    private ReturnToBodyStatus TryWakeSsd(
        NetUserId user,
        Guid characterId)
    {
        if (!_configurationManager.GetCVar(
                NFCCVars.CryoReturnEnabled))
            return ReturnToBodyStatus.Disabled;

        foreach (var (body, info) in _bodyCharacters)
        {
            if (info.User != user || info.Id != characterId)
                continue;

            if (!CanReturnToSsd(body, user, out var mindId))
                return ReturnToBodyStatus.BodyMissing;

            if (!TryComp<MindComponent>(mindId, out var mind))
                return ReturnToBodyStatus.BodyMissing;

            _mind.SetUserId(mindId, user, mind);

            if (mind.OwnedEntity == body)
                _mind.UnVisit(mindId, mind);
            else
                _mind.TransferTo(
                    mindId,
                    body,
                    ghostCheckOverride: true,
                    mind: mind);

            return ReturnToBodyStatus.Success;
        }

        return ReturnToBodyStatus.BodyMissing;
    }
}
