using System.Linq;
using Content.Client._DeepLagoon.Search;
using Content.Shared.Ghost;

namespace Content.Client.UserInterface.Systems.Ghost.Controls;

/// <summary>One projection for the native window and the embedded browser.</summary>
internal sealed class GhostTargetList
{
    internal sealed record Target(GhostWarp Warp, string Company, string Faction, string Job, string Icon)
    {
        public string Id => Warp.Entity.ToString();
        public string Group => Warp.IsGhost ? "ghost" : Company;
        public string Role => Warp.Kind == GhostWarpKind.AdminGhost ? "admin" : Warp.JobId ?? "";
        public string State => Warp.Kind switch
        {
            GhostWarpKind.Dead => "dead",
            GhostWarpKind.Critical => "crit",
            GhostWarpKind.Ghost or GhostWarpKind.AdminGhost => "ghost",
            GhostWarpKind.Point => "point",
            _ => "live",
        };

        public bool Matches(string filter) => filter switch
        {
            "all" => true,
            "off" => Warp.Disconnected,
            "live" => State is "live" or "crit",
            _ => State == filter,
        };
    }

    internal sealed record Row(string Kind, string Id, string Text, int Count = 0, bool Expanded = false,
        Target? Person = null, bool Nested = false);

    public static readonly string[] Filters = ["all", "live", "dead", "off", "ghost"];
    private readonly HashSet<string> _closed = new();
    private readonly HashSet<string> _filteredClosed = new();
    private HashSet<string> Closed => Filter == "all" && Search == "" && Company == "" ? _closed : _filteredClosed;
    private readonly List<string> _visibleGroups = new();
    public readonly List<Row> Rows = new();
    public readonly Dictionary<string, int> Counts = new();
    public readonly List<(string Id, string Text)> Companies = new();
    public string Search { get; private set; } = "";
    public string Filter { get; private set; } = "all";
    public string Company { get; private set; } = "";
    public bool Points { get; private set; }
    public bool CanFold => _visibleGroups.Count > 0;
    public bool ExpandAll => CanFold && _visibleGroups.All(Closed.Contains);
    public int PointCount { get; private set; }
    private Target[] _entries = [];

    public void SetTargets(IEnumerable<Target> entries)
    {
        _entries = entries.OrderBy(t => t.Warp.IsGhost ? 2 : t.Company == "None" ? 1 : 0)
            .ThenBy(t => t.Warp.IsGhost ? "" : t.Faction, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Job, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Warp.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Warp.Entity).ToArray();
        PointCount = _entries.Count(t => t.Warp.IsWarpPoint);
        Companies.Clear();
        Companies.AddRange(_entries.Where(t => !t.Warp.IsWarpPoint && (!t.Warp.IsGhost || t.Warp.JobId != null))
            .Select(t => (t.Company, t.Faction)).Distinct());
        if (!Companies.Any(c => c.Id == Company))
            Company = "";
    }

    public void Change(string action, string id)
    {
        switch (action)
        {
            case "toggle":
                if (!Closed.Remove(id)) Closed.Add(id);
                return;
            case "fold":
                if (ExpandAll) Closed.Clear();
                else Closed.UnionWith(_visibleGroups);
                return;
            case "map":
                Points = !Points;
                return;
            case "filter" when Filters.Contains(id):
                Filter = id;
                break;
            case "company" when id == "" || Companies.Any(c => c.Id == id):
                Company = id;
                break;
            case "search":
                Search = id;
                break;
            case "reset":
                Company = Search = "";
                Filter = "all";
                Points = false;
                break;
            default:
                return;
        }
        _filteredClosed.Clear();
    }

    public void Project(string ghostTitle)
    {
        Rows.Clear();
        _visibleGroups.Clear();
        var entries = _entries.Where(t => !t.Warp.IsWarpPoint &&
            (Company == "" || Company == t.Company) &&
            (string.IsNullOrWhiteSpace(Search) ||
             FuzzySearch.Contains($"{t.Warp.DisplayName} {t.Job} {t.Faction}", Search))).ToArray();
        foreach (var filter in Filters)
            Counts[filter] = entries.Count(t => t.Matches(filter));

        if (Points)
        {
            foreach (var point in _entries.Where(t => t.Warp.IsWarpPoint))
                Rows.Add(new Row("point", point.Id, point.Warp.DisplayName, Person: point));
            return;
        }

        foreach (var group in entries.Where(t => t.Matches(Filter)).GroupBy(t => t.Group))
        {
            var id = group.Key;
            _visibleGroups.Add(id);
            Rows.Add(new Row("group", id, id == "ghost" ? ghostTitle : group.First().Faction,
                group.Count(), !Closed.Contains(id)));
            if (Closed.Contains(id)) continue;

            foreach (var role in group.GroupBy(t => t.Role))
            {
                var nested = role.Count() > 1;
                if (nested)
                {
                    var branch = id + "/" + role.Key;
                    Rows.Add(new Row("role", branch, role.First().Job, role.Count(), !Closed.Contains(branch)));
                    if (Closed.Contains(branch)) continue;
                }

                foreach (var t in role)
                    Rows.Add(new Row("target", t.Id, t.Warp.DisplayName, Person: t, Nested: nested));
            }
        }
    }
}
