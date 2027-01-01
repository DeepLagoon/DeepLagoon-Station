using System.Linq;
using System.Diagnostics.CodeAnalysis;
namespace Content.Shared.Botany.Selector.Map;

/// <summary>Game-thread-only map cache. Snapshot catalogue for the duration of a round;
/// sample ownership must be stored outside this shared cache.</summary>
public sealed class GenomeRoundCache
{
 private readonly HashSet<string> _species;
 private readonly SpeciesTransition[] _rules;
 private readonly GenomeProperty[] _properties;
 private readonly Dictionary<string,HashSet<string>> _excludedBySpecies;
 private readonly Dictionary<string,GenomeMap> _maps = new(StringComparer.Ordinal);
 public string RoundSeed {get;}

 public GenomeRoundCache(string seed,IEnumerable<string> species,IEnumerable<SpeciesTransition> rules,IEnumerable<GenomeProperty> properties,
    IReadOnlyDictionary<string,IReadOnlySet<string>>? excludedBySpecies=null)
 {
   ArgumentException.ThrowIfNullOrWhiteSpace(seed);
   RoundSeed=seed;
   _species=new(species,StringComparer.Ordinal);
   _rules=rules.Where(r=>r.FromSpeciesId!=r.ToSpeciesId && _species.Contains(r.FromSpeciesId) && _species.Contains(r.ToSpeciesId))
      .Distinct().ToArray();
   _properties=properties.ToArray();
   // Snapshot eligibility alongside the catalogue for this round. No client input or live reroll.
   _excludedBySpecies=excludedBySpecies?.Where(pair=>_species.Contains(pair.Key))
      .ToDictionary(pair=>pair.Key,pair=>new HashSet<string>(pair.Value,StringComparer.Ordinal),StringComparer.Ordinal)
      ?? new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
 }
 public GenomeMap Get(string speciesId)=>TryGet(speciesId,out var map) ? map : throw new ArgumentException("Unknown plant species",nameof(speciesId));
 public bool TryGet(string speciesId,[NotNullWhen(true)] out GenomeMap? map)
 {
   map=null;
   if(!_species.Contains(speciesId))return false;
   if(_maps.TryGetValue(speciesId,out map))return true;
   IEnumerable<GenomeProperty> properties=_properties;
   if(_excludedBySpecies.TryGetValue(speciesId,out var excluded))
     properties=_properties.Where(property=>!excluded.Contains(property.Id));
   map=GenomeMapGenerator.Generate(RoundSeed,speciesId,_rules,properties);
   _maps.Add(speciesId,map);
   return true;
 }
}
