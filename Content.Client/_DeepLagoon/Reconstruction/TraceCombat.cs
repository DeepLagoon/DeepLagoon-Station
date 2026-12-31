using System.Linq;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Mobs;

namespace Content.Client._DeepLagoon.Reconstruction;

/// <summary>One sliding, historical scene. There is no inference from aim or marker proximity.</summary>
internal sealed class TraceCombat
{
    internal sealed record Contact(TraceRow Row, float? Amount);
    internal sealed class Shot(TraceRow first)
    {
        public readonly TraceRow First = first;
        public bool Recorded => First.Kind == TraceKind.Shot;
        public int Weapon => Recorded ? First.Subject : First.Source;
        public readonly List<Contact> Contacts = new();
        public bool Ended;
        public bool Miss;
        public string Outcome => Miss ? "промах" : Ended ? "исход неизвестен" : "нет результата в кадре";
    }

    internal sealed class Burst
    {
        public readonly List<Shot> Shots = new();
        public Shot First => Shots[0];
    }

    public readonly List<Burst> Bursts = new();
    public readonly HashSet<int> Participants = new();
    public readonly Dictionary<int, float> Damage = new();
    public readonly HashSet<TraceRow> Returns = new();
    public readonly Dictionary<int, string> Names = new();
    public string Name(int id) => id == 0 ? "неизвестно" : Names.GetValueOrDefault(id) ?? $"#{id}";

    public TraceCombat(TraceFrame frame)
    {
        if (frame.Preview) return;
        foreach (var (id, name) in frame.CombatNames) Names[id] = Clean(name);
        foreach (var m in frame.Markers)
            if (m.Id != 0 && m.Shape is TraceShape.Person or TraceShape.Body or TraceShape.Npc)
                Names.TryAdd(m.Id, Clean(m.Name));

        // Scene is newest-first, including the order of callbacks in a single tick.
        // Related is a salvo, Link is a shot, Subject on impacts is a projectile.
        var shots = new Dictionary<long, Shot>();
        var reflected = new HashSet<(long, int)>();
        var ordered = new List<Shot>();
        for (var i = frame.Scene.Length - 1; i >= 0; i--)
        {
            var row = frame.Scene[i];
            if (row.Time > frame.At || row.Time < frame.At - 10000) continue;
            if (row.Kind is TraceKind.Ray or TraceKind.FlightSegment)
            {
                if (reflected.Contains((row.Link, row.Subject))) Returns.Add(row);
                continue;
            }
            if (row.Kind is not (TraceKind.Shot or TraceKind.Impact or TraceKind.Damage or
                TraceKind.Reflect or TraceKind.Pierce or TraceKind.ShotEnd)) continue;
            if (row.Link == 0 || !shots.TryGetValue(row.Link, out var shot))
            {
                if (row.Kind == TraceKind.ShotEnd) continue;
                shot = new Shot(row);
                ordered.Add(shot);
                if (row.Link > 0) shots[row.Link] = shot;
            }
            if (row.Actor > 0) Participants.Add(row.Actor);
            if (row.Kind == TraceKind.Shot) continue; // Target is ammo.
            if (row.Kind == TraceKind.ShotEnd)
            {
                shot.Ended = true;
                shot.Miss = shot.Recorded && shot.Contacts.Count == 0 &&
                    row.Text is "луч без контакта" or "истекло время полёта";
                continue;
            }
            if (row.Target <= 0) continue;
            Participants.Add(row.Target);
            if (row.Kind == TraceKind.Reflect) reflected.Add((row.Link, row.Subject));

            // Contact, pierce and damage callbacks can describe one impact. Keep
            // multiple damage callbacks, including distinct pellets in the same tick.
            var index = shot.Contacts.FindLastIndex(c => c.Row.Subject == row.Subject &&
                c.Row.Target == row.Target && c.Row.Tick == row.Tick);
            if (index >= 0)
            {
                if (row.Kind is TraceKind.Impact or TraceKind.Pierce) continue;
                if (shot.Contacts[index].Row.Kind is TraceKind.Impact or TraceKind.Pierce)
                    shot.Contacts.RemoveAt(index);
            }
            float? amount = null;
            if (row.Kind == TraceKind.Damage && frame.Damage.TryGetValue(row, out var value))
            {
                amount = value;
                if (value > 0) Damage[row.Target] = Damage.GetValueOrDefault(row.Target) + value;
            }
            shot.Contacts.Add(new Contact(row, amount));
        }

        var last = new Dictionary<(int, int), Burst>();
        foreach (var shot in ordered)
        {
            var key = (shot.First.Actor, shot.Weapon);
            if (!shot.Recorded || key.Actor == 0 || !last.TryGetValue(key, out var burst) ||
                shot.First.Time - burst.Shots[^1].First.Time > 1200)
            {
                burst = new Burst();
                Bursts.Add(burst);
                if (shot.Recorded) last[key] = burst;
            }
            burst.Shots.Add(shot);
        }
        Bursts.Sort((a, b) => b.Shots[^1].First.Time.CompareTo(a.Shots[^1].First.Time));
    }

    private static string Clean(string name) => name.Replace('\r', ' ').Replace('\n', ' ');

    internal static string Health(TraceVitals v)
    {
        var state = v.State switch
        {
            MobState.Alive => " · жив",
            MobState.Critical => " · крит",
            MobState.Dead => " · мёртв",
            _ => ""
        };
        return (v.Known ? $"{v.Remaining / 100d:0.##}/{v.Critical / 100d:0.##} HP" : "HP неизвестно") + state;
    }
}
