using System.Globalization;
using System.Linq;
namespace Content.Shared.Botany.Selector.Map;

public static class GenomeMapGenerator
{
    public const int GenerationVersion = 1;
    private const int Arms = 8;
    private const int Depth = 5;
    private const int MajorCount = 10;

    public static GenomeMap Generate(
        string roundSeed,
        string speciesId,
        IEnumerable<SpeciesTransition> transitions,
        IEnumerable<GenomeProperty> properties)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roundSeed);
        ArgumentException.ThrowIfNullOrWhiteSpace(speciesId);
        if (transitions is null) throw new ArgumentException("Value cannot be null.", nameof(transitions));
        if (properties is null) throw new ArgumentException("Value cannot be null.", nameof(properties));

        var targets = CollectTargets(speciesId, transitions);
        var (minors, majors, keys) = CollectProperties(properties);
        var random = new MapRandom(roundSeed, speciesId);
        random.Shuffle(keys);
        random.Shuffle(majors);

        int[] keyRings = [2, 2, 2, 3, 3, 3, 4, 4];
        random.Shuffle(keyRings);
        var majorSlots = ChooseMajorSlots(keyRings, random);

        var nodes = new List<GenomeNode> { new("root", NodeKind.Root, new(-1, 0, 0, 0), null, null) };
        var edges = new List<GenomeEdge>();
        var tipAngles = new int[Arms];
        int majorIndex = 0;
        for (int ring = 1; ring <= Depth; ring++)
        {
            for (int arm = 0; arm < Arms; arm++)
            {
                string id = Slot(arm, ring);
                int wobble = random.Next(133) - 66;
                int angle = (arm * 450 + (ring % 2 == 0 ? 69 : 0) + wobble + 3600) % 3600;
                var position = new MapPosition(arm, ring, angle, ring * 130 + random.Next(35) - 17);
                if (ring == Depth)
                    tipAngles[arm] = angle;

                GenomeProperty property;
                if (ring == keyRings[arm])
                    property = keys[arm];
                else if (majorSlots.Contains((arm, ring)))
                    property = majors[majorIndex++];
                else
                    property = minors[random.Next(minors.Count)];
                nodes.Add(new(id, property.Kind, position, property.Id, null));

                edges.Add(new(ring == 1 ? "root" : Slot(arm, ring - 1), id));
                int neighbor = (arm + 1) % Arms;
                if (ring > 1 && random.Next(100) < 45)
                    edges.Add(new(id, Slot(neighbor, ring)));
                if (ring > 2 && random.Next(100) < 24)
                    edges.Add(new(Slot(neighbor, ring - 1), id));
            }
        }

        AddTransitions(targets, tipAngles, random, nodes, edges);
        return new GenomeMap(roundSeed, speciesId, nodes, edges);
    }

    private static HashSet<(int Arm, int Ring)> ChooseMajorSlots(int[] keyRings, MapRandom random)
    {
        var candidates = new List<(int Arm, int Ring)>();
        for (int arm = 0; arm < Arms; arm++)
            for (int ring = 2; ring <= Depth; ring++)
                if (ring != keyRings[arm])
                    candidates.Add((arm, ring));

        random.Shuffle(candidates);
        return candidates.Take(MajorCount).ToHashSet();
    }

    private static List<string> CollectTargets(string speciesId, IEnumerable<SpeciesTransition> transitions)
    {
        var targets = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var transition in transitions)
        {
            if (transition is null) throw new ArgumentException("Value cannot be null.", nameof(transition));
            ArgumentException.ThrowIfNullOrWhiteSpace(transition.FromSpeciesId);
            ArgumentException.ThrowIfNullOrWhiteSpace(transition.ToSpeciesId);
            if (transition.FromSpeciesId != speciesId)
                continue;
            if (transition.ToSpeciesId == speciesId)
                throw new ArgumentException("A species transition must change species.", nameof(transitions));
            targets.Add(transition.ToSpeciesId);
        }
        return targets.ToList();
    }

    private static (List<GenomeProperty> Minors, List<GenomeProperty> Majors, List<GenomeProperty> Keys)
        CollectProperties(IEnumerable<GenomeProperty> properties)
    {
        var unique = new SortedDictionary<string, GenomeProperty>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (property is null) throw new ArgumentException("Value cannot be null.", nameof(property));
            ArgumentException.ThrowIfNullOrWhiteSpace(property.Id);
            if (property.Kind is not (NodeKind.Minor or NodeKind.Major or NodeKind.Keystone))
                throw new ArgumentException("A property must be minor, major or keystone.", nameof(properties));
            if (unique.TryGetValue(property.Id, out var previous) && previous.Kind != property.Kind)
                throw new ArgumentException($"Conflicting kinds for property '{property.Id}'.", nameof(properties));
            unique[property.Id] = property;
        }

        var minors = unique.Values.Where(p => p.Kind == NodeKind.Minor).ToList();
        var majors = unique.Values.Where(p => p.Kind == NodeKind.Major).ToList();
        var keys = unique.Values.Where(p => p.Kind == NodeKind.Keystone).ToList();
        if (minors.Count == 0 || majors.Count < MajorCount || keys.Count < Arms)
            throw new ArgumentException("Provide at least 1 minor, 10 major and 8 keystone property IDs.", nameof(properties));
        return (minors, majors, keys);
    }

    private static void AddTransitions(
        List<string> targets, int[] tipAngles, MapRandom random, List<GenomeNode> nodes, List<GenomeEdge> edges)
    {
        int[] arms = Enumerable.Range(0, Arms).ToArray();
        random.Shuffle(arms);
        for (int i = 0; i < targets.Count; i++)
        {
            int arm = arms[i % Arms];
            int layer = i / Arms;
            string target = targets[i];
            string id = "mut-" + target;
            var position = new MapPosition(arm, 6 + layer, (tipAngles[arm] + 115) % 3600, checked(830 + 130 * layer));
            nodes.Add(new(id, NodeKind.Transition, position, null, target));
            edges.Add(new(Slot(arm, 4), id));
            edges.Add(new(Slot(arm, 5), id));
        }
    }

    private static string Slot(int arm, int ring) => arm.ToString(CultureInfo.InvariantCulture) + "-" + ring.ToString(CultureInfo.InvariantCulture);
}
