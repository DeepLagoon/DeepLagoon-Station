using Content.Server.Chat.Managers;
using Content.Shared.Strip;
using Robust.Shared.Player;

namespace Content.Server.Strip;

public sealed class StrippableSystem : SharedStrippableSystem
{
    [Dependency] private IChatManager _chat = default!;

    protected override void NotifyTheftAttempt(EntityUid target, EntityUid item)
    {
        if (TryComp<ActorComponent>(target, out var actor))
            _chat.DispatchServerMessage(actor.PlayerSession,
                Loc.GetString("dl-strip-theft-attempt", ("item", item)), suppressLog: true);
    }
}
