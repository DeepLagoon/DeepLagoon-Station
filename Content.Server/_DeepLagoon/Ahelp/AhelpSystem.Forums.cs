using System.Threading.Tasks;
using Content.Shared._DeepLagoon.Ahelp;
using Robust.Shared.Network;

namespace Content.Server._DeepLagoon.Ahelp;

public sealed partial class AhelpSystem
{
    internal static bool IsHelpLeadRank(string? rank) =>
        rank is "Host" or "Head Admin" or "Хост" or "Главный администратор";

    private async Task<bool> IsHelpLead(Guid actor)
    {
        var admin = await _db.GetAdminDataForAsync(new NetUserId(actor));
        return admin?.Suspended != true && IsHelpLeadRank(admin?.AdminRank?.Name);
    }

    private async Task<AhelpStore.Result> DecideHelpInGame(AhelpRequest request, Guid actor, string name,
        string text, string origin, bool lead)
    {
        var ticket = await Task.Run(() => Store.Get(request.Ticket));
        if (ticket is not { Mentor: false } || actor == ticket.Player)
            return new("forbidden");
        if (ticket.Assignment != request.Assignment || ticket.Assignee.GetValueOrDefault() != request.Recipient)
            return new("assignment_changed");
        if (ticket.Assignee != actor)
        {
            if (!lead || _identity.AhelpDiscordId(actor) is { } discord &&
                (discord == _identity.AhelpDiscordId(ticket.Player) ||
                 ticket.Assignee is { } assigned && discord == _identity.AhelpDiscordId(assigned)))
                return new("forbidden");
            if (ticket.Assignee is { } helper && !await CanHelpOffline(helper))
                return new("assignee_unavailable");
        }
        return await Task.Run(() => Store.Change(request.Ticket, actor, name, request.Action, text, origin, Now,
            lead, request.Assignment, request.Recipient));
    }

    private async Task<AhelpStore.Result> TransferHelp(AhelpTicket ticket, Guid actor, string name,
        AhelpAction action, string input, string origin, bool lead)
    {
        Guid candidate = default;
        if (actor == ticket.Player || _identity.AhelpDiscordId(actor) is { } discord &&
            discord == _identity.AhelpDiscordId(ticket.Player))
            return new("forbidden");
        if (action is AhelpAction.Offer or AhelpAction.Reinstate)
        {
            var fields = input.Split('|', 2);
            if (fields.Length != 2 || string.IsNullOrWhiteSpace(fields[1])) return new("reason_required");
            var user = await _locator.LookupIdByNameOrIdAsync(fields[0].Trim());
            if (user == null) return new("missing");
            candidate = user.UserId.UserId;
            if (_identity.AhelpDiscordId(candidate) is { } other && other == _identity.AhelpDiscordId(ticket.Player) ||
                (ticket.Mentor ? await AccessFor(candidate) == MentorAccess.None : !await CanHelpOffline(candidate)))
                return new("forbidden");
        }
        return await Task.Run(() => Store.Transfer(ticket.Id, actor, name, action, candidate, input, origin, Now, lead));
    }
}
