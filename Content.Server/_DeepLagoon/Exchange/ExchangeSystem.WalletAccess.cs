using Content.Server._NF.Bank;
using Content.Shared.Ghost;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.PDA;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.Exchange;

public sealed record ExchangeWalletBinding(Guid User, int Slot, int Profile, string Address, Guid Version, EntityUid Pda);

public sealed partial class ExchangeSystem
{
    /// <summary>Reuse a server-authenticated PDA wallet without exposing its password or grant to the client.</summary>
    public bool TryGetAuthenticatedWallet(ICommonSession session, out ExchangeWalletBinding binding)
    {
        binding = default!;
        if (!Enabled || session.AttachedEntity is not { } actor || HasComp<GhostComponent>(actor) ||
            !TryComp<MobStateComponent>(actor, out var state) || state.CurrentState != MobState.Alive ||
            !_bank.TryGetCharacter(session, out _, out _, out var slot) ||
            !TryComp<BankCharacterComponent>(actor, out var character) || character.User != session.UserId.UserId ||
            !_walletSessions.TryGetValue(session.UserId.UserId, out var access) || access.Slot != slot ||
            access.Profile != character.Profile || access.Expires < _timing.RealTime ||
            !Exists(access.Pda) || !HasComp<PdaComponent>(access.Pda) || !CarriesWalletPda(actor, access.Pda))
            return false;
        binding = new(session.UserId.UserId, slot, character.Profile, access.Address, access.Version, access.Pda);
        return true;
    }

    private bool CarriesWalletPda(EntityUid actor, EntityUid pda)
    {
        var current = pda;
        for (var depth = 0; depth < 32 && TryComp<TransformComponent>(current, out var xform); depth++)
        {
            current = xform.ParentUid;
            if (current == actor) return true;
            if (!current.Valid) break;
        }
        return false;
    }
}
