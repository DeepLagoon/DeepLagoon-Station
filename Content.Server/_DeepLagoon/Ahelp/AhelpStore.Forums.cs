using System.Text.Json;
using Content.Shared._DeepLagoon.Ahelp;

namespace Content.Server._DeepLagoon.Ahelp;

public sealed partial class AhelpStore
{
    // A copy is stored at creation, including tickets opened by forwarding or while Discord is offline.
    public sealed record Reminders(int QueueMinutes, int AssigneeMinutes, int LeadMinutes,
        string QueueText, string AssigneeText, string LeadText, int GameDelaySeconds,
        int GameRepeatSeconds, string GameText, int ReviewHours)
    {
        private static bool ValidText(string? value) =>
            value is { Length: <= 300 } && !string.IsNullOrWhiteSpace(value) && !value.Contains('\n') && !value.Contains('\r');

        public bool Valid() => QueueMinutes is >= 1 and <= 10080 && AssigneeMinutes >= 1 &&
            LeadMinutes > AssigneeMinutes && LeadMinutes <= 10080 && ReviewHours is >= 1 and <= 8760 &&
            GameDelaySeconds is >= 0 and <= 604800 && GameRepeatSeconds is >= 0 and <= 604800 &&
            ValidText(QueueText) && ValidText(AssigneeText) && ValidText(LeadText) &&
            (GameText == "" || ValidText(GameText));
    }

    private static readonly JsonSerializerOptions SettingsJson = new(JsonSerializerDefaults.Web);

    public void SetForumModes(bool admin, bool mentor, Reminders? adminSettings = null, Reminders? mentorSettings = null)
    {
        if ((adminSettings == null) != (mentorSettings == null) ||
            adminSettings?.Valid() == false || mentorSettings?.Valid() == false)
            throw new ArgumentException("Invalid ticket reminders.");
        Write(() =>
        {
            Execute("""
                INSERT OR REPLACE INTO ahelp_state(name,value)
                VALUES ('forum-ahelp',$admin),('forum-mhelp',$mentor)
                """, ("$admin", admin ? "1" : "0"), ("$mentor", mentor ? "1" : "0"));
            if (adminSettings != null && mentorSettings != null)
            {
                Execute("""
                    INSERT OR REPLACE INTO ahelp_state(name,value)
                    VALUES ('reminders-ahelp',$admin),('reminders-mhelp',$mentor)
                    """, ("$admin", JsonSerializer.Serialize(adminSettings, SettingsJson)),
                    ("$mentor", JsonSerializer.Serialize(mentorSettings, SettingsJson)));
            }
            return true;
        });
    }

    public Reminders? TicketReminders(Guid id)
    {
        lock (_lock)
        {
            using var cmd = Command("SELECT reminders FROM tickets WHERE id=$id", ("$id", id.ToString()));
            return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Reminders>(json, SettingsJson) : null;
        }
    }

    public sealed record GameReminder(bool Mentor, int DelaySeconds, int RepeatSeconds, string Text, HashSet<Guid> Excluded);

    // Keep a single alert for identical schedules even if Discord settings differ.
    public GameReminder[] GameReminders(long now, int defaultDelay, int defaultRepeat)
    {
        lock (_lock)
        {
            var profiles = new List<(bool Mentor, string? Json)>();
            using (var command = Command("SELECT DISTINCT mentor,reminders FROM tickets WHERE archived=0 AND status=0"))
            using (var rows = command.ExecuteReader())
            {
                while (rows.Read())
                    profiles.Add((rows.GetBoolean(0), rows.IsDBNull(1) ? null : rows.GetString(1)));
            }

            var groups = new Dictionary<(bool, int, int, string), GameReminder>();
            foreach (var (mentor, json) in profiles)
            {
                var policy = json == null ? null : JsonSerializer.Deserialize<Reminders>(json, SettingsJson);
                var delay = policy is { GameDelaySeconds: > 0 } ? policy.GameDelaySeconds : defaultDelay;
                var repeat = policy is { GameRepeatSeconds: > 0 } ? policy.GameRepeatSeconds : defaultRepeat;
                var text = policy?.GameText ?? (mentor ? "" : AhelpSystem.Reminder);
                var excluded = mentor ? MentorReminderExclusions(now - delay, json) : ReminderAssignees(now - delay, json);
                if (excluded == null) continue;
                if (groups.TryGetValue((mentor, delay, repeat, text), out var prior))
                    prior.Excluded.IntersectWith(excluded);
                else
                    groups.Add((mentor, delay, repeat, text), new GameReminder(mentor, delay, repeat, text, excluded));
            }
            return [.. groups.Values];
        }
    }

    private bool Excluded(Guid ticket, Guid actor)
    {
        using var check = Command("SELECT 1 FROM mentor_exclusions WHERE ticket=$ticket AND uid=$actor",
            ("$ticket", ticket.ToString()), ("$actor", actor.ToString()));
        return check.ExecuteScalar() != null;
    }

    public Result Transfer(Guid id, Guid actor, string name, AhelpAction action, Guid candidate,
        string reason, string origin, long now, bool lead = false)
        => Write(() =>
        {
            if (FindEvent(origin) is { } prior) return new Result("", prior);
            if (Find(id) is not { Forum: true } ticket || actor == ticket.Player)
                return new Result("forbidden");
            if (action == AhelpAction.Reinstate && ticket.Mentor && lead && ticket.Status < AhelpStatus.Closing &&
                !string.IsNullOrWhiteSpace(reason) && Excluded(id, candidate))
            {
                Execute("DELETE FROM mentor_exclusions WHERE ticket=$ticket AND uid=$candidate",
                    ("$ticket", id.ToString()), ("$candidate", candidate.ToString()));
                return Add(ticket, "reinstated", actor, name, reason, true, origin, now);
            }
            if (ticket.Status != AhelpStatus.Claimed || Excluded(id, actor)) return new Result("forbidden");
            if (action == AhelpAction.Offer && actor == ticket.Assignee && candidate != Guid.Empty &&
                candidate != actor && candidate != ticket.Player && !Excluded(id, candidate) && !string.IsNullOrWhiteSpace(reason))
            {
                Execute("UPDATE tickets SET offered_to=$candidate WHERE id=$id",
                    ("$candidate", candidate.ToString()), ("$id", id.ToString()));
                return Add(Find(id)!, "offered", actor, name, reason, true, origin, now);
            }
            if (action == AhelpAction.Release && !ticket.Mentor && actor == ticket.Assignee && !string.IsNullOrWhiteSpace(reason))
                return ReleaseAssignment(id, actor, now, reason);
            if (ticket.OfferedTo != actor || action is not (AhelpAction.ConfirmTransfer or AhelpAction.DeclineTransfer))
                return new Result("forbidden");
            Execute("UPDATE tickets SET offered_to=NULL WHERE id=$id", ("$id", id.ToString()));
            if (action == AhelpAction.DeclineTransfer)
                return Add(Find(id)!, "declined", actor, name, "", true, origin, now);
            var claim = Add(ticket, "claimed", actor, name, "Передача принята", false, origin, now);
            Execute("""
                UPDATE tickets SET assignee=$actor,assignee_name=$name,assignment=$event,review_reply=0 WHERE id=$id
                """, ("$actor", actor.ToString()), ("$name", name), ("$event", claim.Event!.Id), ("$id", id.ToString()));
            return new Result("", FindEvent(origin), true);
        });
}
