using System.Linq;
using System.Text.RegularExpressions;
using Content.Shared._Mono.Company;
using Content.Shared._NF.Bank;
using Content.Shared.CCVar;
using Content.Shared.Chat.TypingIndicator;
using Content.Shared.GameTicking;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Roles;
using Content.Shared.Traits;
using Robust.Shared.Collections;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.Shared.Preferences
{
    /// <summary>
    /// Character profile. Looks immutable, but uses non-immutable semantics internally for serialization/code sanity purposes.
    /// </summary>
    [DataDefinition]
    [Serializable, NetSerializable]
    public sealed partial class HumanoidCharacterProfile : ICharacterProfile
    {
        // Basic and extended Latin letters, Cyrillic (including Ё/ё), comma, space and hyphen.
        private const string AllowedNameCharacters = @"A-Za-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u00FF\u0100-\u017F\u0400-\u04FF, \-";
        private static readonly Regex RestrictedNameCharactersRegex = new($"[^{AllowedNameCharacters}]");
        private static readonly Regex RestrictedSynthNameCharactersRegex = new($"[^{AllowedNameCharacters}0-9]");
        private static readonly Regex ICNameCaseRegex = new(@"^(?<word>\w)|\b(?<word>\w)(?=\w*$)");

        public const int MaxNameLength = 32;
        public const int MaxLoadoutNameLength = 32;
        public const int MaxDescLength = 4096;
        public const int MaxCustomSpeciesNameLength = 48;

        public const long DefaultBalance = 75000;

        //private readonly Dictionary<string, JobPriority> _jobPriorities; // Frontier: commented out during merge.
        //private readonly List<string> _antagPreferences; // Frontier: commented out during merge.
        //private readonly List<string> _traitPreferences; // Frontier: commented out during merge.

        /// <summary>
        /// Job preferences for initial spawn.
        /// </summary>
        [DataField]
        private Dictionary<ProtoId<JobPrototype>, JobPriority> _jobPriorities = new()
        {
            {
                SharedGameTicker.FallbackOverflowJob, JobPriority.High
            }
        };

        /// <summary>
        /// Antags we have opted in to.
        /// </summary>
        [DataField]
        private HashSet<ProtoId<AntagPrototype>> _antagPreferences = new();

        /// <summary>
        /// Enabled traits.
        /// </summary>
        [DataField]
        private HashSet<ProtoId<TraitPrototype>> _traitPreferences = new();

        /// <summary>
        /// <see cref="_loadouts"/>
        /// </summary>
        public IReadOnlyDictionary<string, RoleLoadout> Loadouts => _loadouts;

        [DataField]
        private Dictionary<string, RoleLoadout> _loadouts = new();

        [DataField]
        public string Name { get; set; } = "John Doe";

        /// <summary>
        /// Detailed text that can appear for the character if <see cref="CCVars.FlavorText"/> is enabled.
        /// </summary>
        [DataField]
        public string FlavorText { get; set; } = string.Empty;

        [DataField] public string OocNotes { get; set; } = string.Empty;
        [DataField] public string HeadshotId { get; set; } = string.Empty;
        /// <summary>Empty keeps the species' normal reagent color; a value overrides only this character's blood.</summary>
        [DataField] public string BloodColor { get; set; } = string.Empty;
        public HumanoidCharacterProfile WithBloodColor(string value) => new(this) { BloodColor = NormalizeBloodColor(value) };
        private static string NormalizeBloodColor(string? value) =>
            value is { Length: 7 } && value[0] == '#' && Color.TryFromHex(value, out var color)
                ? color.WithAlpha(1f).ToHexNoAlpha() : string.Empty;
        public HumanoidCharacterProfile WithHeadshotId(string value) => new(this) { HeadshotId = value };
        public HumanoidCharacterProfile WithOocNotes(string value) => new(this) { OocNotes = value };

        /// <summary>
        /// Associated <see cref="SpeciesPrototype"/> for this profile.
        /// </summary>
        [DataField]
        public ProtoId<SpeciesPrototype> Species { get; set; } = SharedHumanoidAppearanceSystem.DefaultSpecies;

        [DataField]
        public string CustomSpeciesName { get; set; } = string.Empty;

        public HumanoidCharacterProfile WithCustomSpeciesName(string value) =>
            new(this) { CustomSpeciesName = NormalizeCustomSpeciesName(value) };

        private static string NormalizeCustomSpeciesName(string value)
        {
            var text = new string(value.Where(c => !char.IsControl(c) && c is not '\u2028' and not '\u2029').ToArray()).Trim();
            if (text.Length <= MaxCustomSpeciesNameLength)
                return text;

            var length = MaxCustomSpeciesNameLength;
            if (char.IsHighSurrogate(text[length - 1]))
                length--;

            return text[..length].TrimEnd();
        }

        [DataField]
        public int Age { get; set; } = 18;

        [DataField]
        public Sex Sex { get; private set; } = Sex.Male;

        [DataField]
        public Gender Gender { get; private set; } = Gender.Male;

        [DataField] // Frontier: Bank balance
        public long BankBalance { get; private set; } = DefaultBalance; // Frontier: Bank balance

        /// <summary>
        /// <see cref="Appearance"/>
        /// </summary>
        public ICharacterAppearance CharacterAppearance => Appearance;

        /// <summary>
        /// Stores markings, eye colors, etc for the profile.
        /// </summary>
        [DataField]
        public HumanoidCharacterAppearance Appearance { get; set; } = new();

        /// <summary>
        /// When spawning into a round what's the preferred spot to spawn.
        /// </summary>
        [DataField]
        public SpawnPriorityPreference SpawnPriority { get; private set; } = SpawnPriorityPreference.None;

        /// <summary>
        /// <see cref="_jobPriorities"/>
        /// </summary>
        public IReadOnlyDictionary<ProtoId<JobPrototype>, JobPriority> JobPriorities => _jobPriorities;

        /// <summary>
        /// <see cref="_antagPreferences"/>
        /// </summary>
        public IReadOnlySet<ProtoId<AntagPrototype>> AntagPreferences => _antagPreferences;

        /// <summary>
        /// <see cref="_traitPreferences"/>
        /// </summary>
        public IReadOnlySet<ProtoId<TraitPrototype>> TraitPreferences => _traitPreferences;

        public bool UnrestrictedMarkings => Species.Id == "Synth" || TraitPreferences.Contains("GeneticModification");

        /// <summary>
        /// If we're unable to get one of our preferred jobs do we spawn as a fallback job or do we stay in lobby.
        /// </summary>
        [DataField]
        public PreferenceUnavailableMode PreferenceUnavailable { get; private set; } =
            PreferenceUnavailableMode.SpawnAsOverflow;

        /// <summary>
        /// The company affiliation of the character
        /// </summary>
        [DataField]
        public string Company { get; private set; } = "None";

        // Mono start
        [DataField]
        public List<string> Flags { get; private set; } = [];

        [DataField]
        public List<PersistentProfileComponent> Components { get; private set; } = [];

        [DataField]
        public List<PersistentProfileItem> Items { get; private set; } = [];
        // Mono end

        public HumanoidCharacterProfile(
            string name,
            string flavortext,
            string species,
            int age,
            Sex sex,
            Gender gender,
            long bankBalance,
            HumanoidCharacterAppearance appearance,
            SpawnPriorityPreference spawnPriority,
            Dictionary<ProtoId<JobPrototype>, JobPriority> jobPriorities,
            PreferenceUnavailableMode preferenceUnavailable,
            HashSet<ProtoId<AntagPrototype>> antagPreferences,
            HashSet<ProtoId<TraitPrototype>> traitPreferences,
            Dictionary<string, RoleLoadout> loadouts,
            string company = "None",
            IEnumerable<string>? flags = null, // Mono
            IEnumerable<PersistentProfileComponent>? components = null, // Mono
            IEnumerable<PersistentProfileItem>? items = null) // Mono
        {
            Name = name;
            FlavorText = flavortext;
            Species = species;
            Age = age;
            Sex = sex;
            Gender = gender;
            BankBalance = bankBalance;
            Appearance = appearance;
            SpawnPriority = spawnPriority;
            _jobPriorities = jobPriorities;
            PreferenceUnavailable = preferenceUnavailable;
            _antagPreferences = antagPreferences;
            _traitPreferences = traitPreferences;
            _loadouts = loadouts;
            Company = company;
            // Mono start
            Flags = flags is null ? [] : [..flags];
            Components = components is null ? [] : [..components];
            Items = items is null ? [] : [..items];
            // Mono end
        }

        /// <summary>Copy constructor but with overridable references (to prevent useless copies)</summary>
        private HumanoidCharacterProfile(
            HumanoidCharacterProfile other,
            Dictionary<ProtoId<JobPrototype>, JobPriority> jobPriorities,
            HashSet<ProtoId<AntagPrototype>> antagPreferences,
            HashSet<ProtoId<TraitPrototype>> traitPreferences,
            Dictionary<string, RoleLoadout> loadouts)
            : this(other.Name, other.FlavorText, other.Species, other.Age, other.Sex, other.Gender, other.BankBalance, other.Appearance, other.SpawnPriority,
                jobPriorities, other.PreferenceUnavailable, antagPreferences, traitPreferences, loadouts, other.Company,
                other.Flags, other.Components, other.Items) // Mono
        {
            CopyInteractionPanelPreferences(other);
            OocNotes = other.OocNotes;
            HeadshotId = other.HeadshotId;
            BloodColor = other.BloodColor;
            CustomSpeciesName = other.CustomSpeciesName;
            SpeechBarks = other.SpeechBarks.Sanitize();
        }

        /// <summary>Copy constructor</summary>
        public HumanoidCharacterProfile(HumanoidCharacterProfile other)
            : this(other.Name,
                other.FlavorText,
                other.Species,
                other.Age,
                other.Sex,
                other.Gender,
                other.BankBalance,
                other.Appearance.Clone(),
                other.SpawnPriority,
                new Dictionary<ProtoId<JobPrototype>, JobPriority>(other.JobPriorities),
                other.PreferenceUnavailable,
                new HashSet<ProtoId<AntagPrototype>>(other.AntagPreferences),
                new HashSet<ProtoId<TraitPrototype>>(other.TraitPreferences),
                new Dictionary<string, RoleLoadout>(other.Loadouts),
                other.Company,
                other.Flags, // Mono
                other.Components, // Mono
                other.Items) // Mono
        {
            CopyInteractionPanelPreferences(other);
            OocNotes = other.OocNotes;
            HeadshotId = other.HeadshotId;
            BloodColor = other.BloodColor;
            CustomSpeciesName = other.CustomSpeciesName;
            SpeechBarks = other.SpeechBarks.Sanitize();
        }

        /// <summary>
        ///     Get the default humanoid character profile, using internal constant values.
        ///     Defaults to <see cref="SharedHumanoidAppearanceSystem.DefaultSpecies"/> for the species.
        /// </summary>
        /// <returns></returns>
        public HumanoidCharacterProfile()
        {
        }

        /// <summary>
        ///     Return a default character profile, based on species.
        /// </summary>
        /// <param name="species">The species to use in this default profile. The default species is <see cref="SharedHumanoidAppearanceSystem.DefaultSpecies"/>.</param>
        /// <returns>Humanoid character profile with default settings.</returns>
        public static HumanoidCharacterProfile DefaultWithSpecies(string? species = null)
        {
            return new()
            {
                Species = species ?? SharedHumanoidAppearanceSystem.DefaultSpecies,
            };
        }

        // TODO: This should eventually not be a visual change only.
        public static HumanoidCharacterProfile Random(HashSet<string>? ignoredSpecies = null, long balance = DefaultBalance)
        {
            var prototypeManager = IoCManager.Resolve<IPrototypeManager>();
            var random = IoCManager.Resolve<IRobustRandom>();

            var species = random.Pick(prototypeManager
                .EnumeratePrototypes<SpeciesPrototype>()
                .Where(x => ignoredSpecies == null ? x.RoundStart : x.RoundStart && !ignoredSpecies.Contains(x.ID))
                .ToArray()
            ).ID;

            return RandomWithSpecies(species: species, balance: balance);
        }

        public static HumanoidCharacterProfile RandomWithSpecies(string? species = null, long balance = DefaultBalance)
        {
            species ??= SharedHumanoidAppearanceSystem.DefaultSpecies.Id;
            var prototypeManager = IoCManager.Resolve<IPrototypeManager>();
            var random = IoCManager.Resolve<IRobustRandom>();

            var sex = Sex.Unsexed;
            var age = 18;
            if (prototypeManager.TryIndex<SpeciesPrototype>(species, out var speciesPrototype))
            {
                sex = random.Pick(speciesPrototype.Sexes);
                age = random.Next(speciesPrototype.MinAge, speciesPrototype.OldAge); // people don't look and keep making 119 year old characters with zero rp, cap it at middle aged
            }

            var gender = Gender.Epicene;

            switch (sex)
            {
                case Sex.Male:
                    gender = Gender.Male;
                    break;
                case Sex.Female:
                    gender = Gender.Female;
                    break;
            }

            var name = GetName(species, gender);
            return new HumanoidCharacterProfile()
            {
                Name = name,
                Sex = sex,
                Age = age,
                Gender = gender,
                Species = species ?? SharedHumanoidAppearanceSystem.DefaultSpecies,
                Appearance = HumanoidCharacterAppearance.Random(species ?? SharedHumanoidAppearanceSystem.DefaultSpecies.Id, sex),
            };
        }

        public HumanoidCharacterProfile WithName(string name)
        {
            return new(this) { Name = name };
        }

        public HumanoidCharacterProfile WithFlavorText(string flavorText)
        {
            return new(this) { FlavorText = flavorText };
        }

        public HumanoidCharacterProfile WithAge(int age)
        {
            return new(this) { Age = age };
        }

        public HumanoidCharacterProfile WithSex(Sex sex)
        {
            return new(this) { Sex = sex };
        }

        public HumanoidCharacterProfile WithGender(Gender gender)
        {
            return new(this) { Gender = gender };
        }

        // Frontier: this is probably an issue and should be removed.
        public HumanoidCharacterProfile WithBankBalance(long bankBalance)
        {
            return new(this) { BankBalance = bankBalance };
        }
        // End Frontier

        public HumanoidCharacterProfile WithSpecies(string species)
        {
            return new(this) { Species = species };
        }


        public HumanoidCharacterProfile WithCharacterAppearance(HumanoidCharacterAppearance appearance)
        {
            return new(this) { Appearance = appearance };
        }

        public HumanoidCharacterProfile WithSpawnPriorityPreference(SpawnPriorityPreference spawnPriority)
        {
            return new(this) { SpawnPriority = spawnPriority };
        }

        public HumanoidCharacterProfile WithJobPriorities(IEnumerable<KeyValuePair<ProtoId<JobPrototype>, JobPriority>> jobPriorities)
        {
            var dictionary = new Dictionary<ProtoId<JobPrototype>, JobPriority>(jobPriorities);
            var hasHighPrority = false;

            foreach (var (key, value) in dictionary)
            {
                if (value == JobPriority.Never)
                    dictionary.Remove(key);
                else if (value != JobPriority.High)
                    continue;

                if (hasHighPrority)
                    dictionary[key] = JobPriority.Medium;

                hasHighPrority = true;
            }

            return new(this)
            {
                _jobPriorities = dictionary
            };
        }

        public HumanoidCharacterProfile WithJobPriority(ProtoId<JobPrototype> jobId, JobPriority priority)
        {
            var dictionary = new Dictionary<ProtoId<JobPrototype>, JobPriority>(_jobPriorities);
            if (priority == JobPriority.Never)
            {
                dictionary.Remove(jobId);
            }
            else if (priority == JobPriority.High)
            {
                // There can only ever be one high priority job.
                foreach (var (job, value) in dictionary)
                {
                    if (value == JobPriority.High)
                        dictionary[job] = JobPriority.Medium;
                }

                dictionary[jobId] = priority;
            }
            else
            {
                dictionary[jobId] = priority;
            }

            return new(this)
            {
                _jobPriorities = dictionary,
            };
        }

        public HumanoidCharacterProfile WithPreferenceUnavailable(PreferenceUnavailableMode mode)
        {
            return new(this) { PreferenceUnavailable = mode };
        }

        public HumanoidCharacterProfile WithCompany(string company)
        {
            return new(this) { Company = company };
        }

        // Mono start
        public HumanoidCharacterProfile WithPersistentData(
            IEnumerable<string> flags,
            IEnumerable<PersistentProfileComponent> components,
            IEnumerable<PersistentProfileItem> items)
        {
            return new(this)
            {
                Flags = [..flags],
                Components = [..components],
                Items = [..items],
            };
        }
        // Mono end

        public HumanoidCharacterProfile WithAntagPreferences(IEnumerable<ProtoId<AntagPrototype>> antagPreferences)
        {
            return new(this)
            {
                _antagPreferences = new(antagPreferences),
            };
        }

        public HumanoidCharacterProfile WithAntagPreference(ProtoId<AntagPrototype> antagId, bool pref)
        {
            var list = new HashSet<ProtoId<AntagPrototype>>(_antagPreferences);
            if (pref)
            {
                list.Add(antagId);
            }
            else
            {
                list.Remove(antagId);
            }

            return new(this)
            {
                _antagPreferences = list,
            };
        }

        public HumanoidCharacterProfile WithTraitPreference(ProtoId<TraitPrototype> traitId, IPrototypeManager protoManager)
        {
            if (!protoManager.TryIndex(traitId, out var trait) || trait.Disabled)
                return new(this);
            return new(this)
            {
                _traitPreferences = new HashSet<ProtoId<TraitPrototype>>(_traitPreferences) { traitId },
            };
        }

        public HumanoidCharacterProfile WithoutTraitPreference(ProtoId<TraitPrototype> traitId, IPrototypeManager protoManager)
        {
            var list = new HashSet<ProtoId<TraitPrototype>>(_traitPreferences);
            list.Remove(traitId);

            return new(this)
            {
                _traitPreferences = list,
            };
        }

        public HumanoidCharacterProfile WithoutAllTraitPreferences()
        {
            return new(this)
            {
                _traitPreferences = new HashSet<ProtoId<TraitPrototype>>(),
            };
        }

        public string Summary =>
            Loc.GetString(
                "humanoid-character-profile-summary",
                ("name", Name),
                ("gender", Gender.ToString().ToLowerInvariant()),
                ("age", Age)
            );

        // Frontier
        public string BankBalanceText => BankSystemExtensions.ToSpesoString(BankBalance);

        public bool MemberwiseEquals(ICharacterProfile maybeOther)
        {
            if (maybeOther is not HumanoidCharacterProfile other) return false;
            if (Name != other.Name) return false;
            if (Age != other.Age) return false;
            if (Sex != other.Sex) return false;
            if (Gender != other.Gender) return false;
            if (BankBalance != other.BankBalance) return false;
            if (PreferenceUnavailable != other.PreferenceUnavailable) return false;
            if (SpawnPriority != other.SpawnPriority) return false;
            if (Species != other.Species || CustomSpeciesName != other.CustomSpeciesName) return false;
            if (Company != other.Company) return false;
            if (!Flags.SequenceEqual(other.Flags)) return false; // Mono
            if (!Components.SequenceEqual(other.Components)) return false; // Mono
            if (!Items.SequenceEqual(other.Items)) return false; // Mono
            if (!InteractionPanelPreferencesEqual(other) || SpeechBarks != other.SpeechBarks) return false;
            if (!_jobPriorities.SequenceEqual(other._jobPriorities)) return false;
            if (!_antagPreferences.SequenceEqual(other._antagPreferences)) return false;
            if (!_traitPreferences.SequenceEqual(other._traitPreferences)) return false;
            if (FlavorText != other.FlavorText || OocNotes != other.OocNotes || HeadshotId != other.HeadshotId) return false;
            if (BloodColor != other.BloodColor) return false;
            if (!Appearance.MemberwiseEquals(other.Appearance)) return false;

            // Compare loadouts
            if (Loadouts.Count != other.Loadouts.Count)
                return false;

            foreach (var (key, loadout) in Loadouts)
            {
                if (!other.Loadouts.TryGetValue(key, out var otherLoadout))
                    return false;

                if (loadout != otherLoadout)
                    return false;
            }

            return true;
        }

        public void EnsureValid(ICommonSession session, IDependencyCollection collection)
        {
            ValidateInteractionPanelPreferences();
            SpeechBarks = SpeechBarks.Sanitize();
            var configManager = collection.Resolve<IConfigurationManager>();
            var prototypeManager = collection.Resolve<IPrototypeManager>();
            if (!SharedTypingIndicatorSystem.IsCharacterIndicator(prototypeManager, SpeechBarks.TypingIndicator))
                SpeechBarks.TypingIndicator = SharedTypingIndicatorSystem.InitialIndicatorId.Id;
            if (SpeechBarks.Voice.Length != 0)
            {
                if (!prototypeManager.TryIndex<Content.Shared._DeepLagoon.Speech.SpeechBarkVoicePrototype>(SpeechBarks.Voice, out var voice) || voice.Hidden)
                    SpeechBarks.Voice = "";
                else
                    SpeechBarks = SpeechBarks.ForVoice(voice);
            }

            if (!prototypeManager.TryIndex(Species, out var speciesPrototype) || speciesPrototype.RoundStart == false)
            {
                Species = SharedHumanoidAppearanceSystem.DefaultSpecies;
                speciesPrototype = prototypeManager.Index(Species);
            }

            var sex = Sex switch
            {
                Sex.Male => Sex.Male,
                Sex.Female => Sex.Female,
                Sex.Unsexed => Sex.Unsexed,
                _ => Sex.Male // Invalid enum values.
            };

            // ensure the species can be that sex and their age fits the founds
            if (!speciesPrototype.Sexes.Contains(sex))
                sex = speciesPrototype.Sexes[0];

            var age = Math.Clamp(Age, speciesPrototype.MinAge, speciesPrototype.MaxAge);

            var gender = Gender switch
            {
                Gender.Epicene => Gender.Epicene,
                Gender.Female => Gender.Female,
                Gender.Male => Gender.Male,
                Gender.Neuter => Gender.Neuter,
                _ => Gender.Epicene // Invalid enum values.
            };

            string name;
            if (string.IsNullOrEmpty(Name))
            {
                name = GetName(Species, gender);
            }
            else if (Name.Length > MaxNameLength)
            {
                name = Name[..MaxNameLength];
            }
            else
            {
                name = Name;
            }

            name = name.Trim();

            if (configManager.GetCVar(CCVars.RestrictedNames) && Species != "IPC")
            {
                var restrictedCharacters = Species == "Synth"
                    ? RestrictedSynthNameCharactersRegex
                    : RestrictedNameCharactersRegex;
                name = restrictedCharacters.Replace(name, string.Empty);
            }

            if (configManager.GetCVar(CCVars.ICNameCase))
            {
                // This regex replaces the first character of the first and last words of the name with their uppercase version
                name = ICNameCaseRegex.Replace(name, m => m.Groups["word"].Value.ToUpper());
            }

            if (string.IsNullOrEmpty(name))
            {
                name = GetName(Species, gender);
            }

            var flavortext = FlavorText[..Math.Min(FlavorText.Length, MaxDescLength)];
            OocNotes = OocNotes[..Math.Min(OocNotes.Length, MaxDescLength)];
            CustomSpeciesName = NormalizeCustomSpeciesName(CustomSpeciesName);
            BloodColor = NormalizeBloodColor(BloodColor);

            // Frontier
            //make sure theres no funny bank stuff going on
            var bankBalance = BankBalance;
            if (BankBalance <= 0)
            {
                bankBalance = 0;
            }
            // End Frontier

            var appearance = HumanoidCharacterAppearance.EnsureValid(Appearance, Species, Sex, UnrestrictedMarkings);
            var markingGlowAllowed = collection.Resolve<IEntityManager>()
                .System<Content.Shared._DeepLagoon.DiscordLink.SharedDiscordBoostSystem>().CanUseMarkingGlow(session);
            appearance.Markings = appearance.Markings.Select(marking =>
            {
                var validated = new Content.Shared.Humanoid.Markings.Marking(marking);
                if (!markingGlowAllowed || !prototypeManager.Index<Content.Shared.Humanoid.Markings.MarkingPrototype>(marking.MarkingId).CanGlow)
                    validated.SetUnshaded(false);
                return validated;
            }).ToList();

            var prefsUnavailableMode = PreferenceUnavailable switch
            {
                PreferenceUnavailableMode.StayInLobby => PreferenceUnavailableMode.StayInLobby,
                PreferenceUnavailableMode.SpawnAsOverflow => PreferenceUnavailableMode.SpawnAsOverflow,
                _ => PreferenceUnavailableMode.StayInLobby // Invalid enum values.
            };

            var spawnPriority = SpawnPriority switch
            {
                SpawnPriorityPreference.None => SpawnPriorityPreference.None,
                SpawnPriorityPreference.Arrivals => SpawnPriorityPreference.Arrivals,
                SpawnPriorityPreference.Cryosleep => SpawnPriorityPreference.Cryosleep,
                SpawnPriorityPreference.Apartment => SpawnPriorityPreference.Apartment,
                _ => SpawnPriorityPreference.None // Invalid enum values.
            };

            var priorities = new Dictionary<ProtoId<JobPrototype>, JobPriority>(JobPriorities
                .Where(p => prototypeManager.TryIndex<JobPrototype>(p.Key, out var job) && job.SetPreference && p.Value switch
                {
                    JobPriority.Never => false, // Drop never since that's assumed default.
                    JobPriority.Low => true,
                    JobPriority.Medium => true,
                    JobPriority.High => true,
                    _ => false
                }));

            var hasHighPrio = false;
            foreach (var (key, value) in priorities)
            {
                if (value != JobPriority.High)
                    continue;

                if (hasHighPrio)
                    priorities[key] = JobPriority.Medium;
                hasHighPrio = true;
            }

            var antags = AntagPreferences
                .Where(id => prototypeManager.TryIndex(id, out var antag) && antag.SetPreference)
                .ToList();

            var traits = TraitPreferences
                         .Where(id => prototypeManager.TryIndex(id, out var trait) && !trait.Disabled)
                         .ToList();

            Name = name;
            FlavorText = flavortext;
            Age = age;
            Sex = sex;
            Gender = gender;
            BankBalance = bankBalance;
            Appearance = appearance;
            SpawnPriority = spawnPriority;

            EnsureValidCompany(session, collection);

            _jobPriorities.Clear();

            foreach (var (job, priority) in priorities)
            {
                _jobPriorities.Add(job, priority);
            }

            PreferenceUnavailable = prefsUnavailableMode;

            _antagPreferences.Clear();
            _antagPreferences.UnionWith(antags);

            _traitPreferences.Clear();
            _traitPreferences.UnionWith(GetValidTraits(traits, prototypeManager));

            // Checks prototypes exist for all loadouts and dump / set to default if not.
            var toRemove = new ValueList<string>();

            foreach (var (roleName, loadouts) in _loadouts)
            {
                if (!prototypeManager.HasIndex<RoleLoadoutPrototype>(roleName))
                {
                    toRemove.Add(roleName);
                    continue;
                }

                loadouts.EnsureValid(this, session, collection);
            }

            foreach (var value in toRemove)
            {
                _loadouts.Remove(value);
            }
        }

        /// <summary>
        /// Takes in an IEnumerable of traits and returns a List of the valid traits.
        /// </summary>
        public List<ProtoId<TraitPrototype>> GetValidTraits(IEnumerable<ProtoId<TraitPrototype>> traits, IPrototypeManager protoManager)
        {
            // Retain the selection for the editor to repair after balance/configuration changes.
            // The server checks the complete budget and requirements before applying any effects.
            return traits.Where(id => protoManager.TryIndex(id, out var trait) && !trait.Disabled)
                .Distinct().ToList();
        }

        public void EnsureValidCompany(ICommonSession session, IDependencyCollection collection)
        {
            if (string.IsNullOrEmpty(Company) || Company == "None")
                return;

            if (!collection.Resolve<IPrototypeManager>().TryIndex<CompanyPrototype>(Company, out var company) ||
                company.Personal && !collection.Resolve<ICompanyMembership>().IsMember(session.UserId, company.ID))
                Company = "None";
        }

        public ICharacterProfile Validated(ICommonSession session, IDependencyCollection collection)
        {
            var profile = new HumanoidCharacterProfile(this);
            profile.EnsureValid(session, collection);
            return profile;
        }

        // sorry this is kind of weird and duplicated,
        /// working inside these non entity systems is a bit wack
        public static string GetName(string species, Gender gender)
        {
            var namingSystem = IoCManager.Resolve<IEntitySystemManager>().GetEntitySystem<NamingSystem>();
            return namingSystem.GetName(species, gender);
        }

        public override bool Equals(object? obj)
        {
            return ReferenceEquals(this, obj) || obj is HumanoidCharacterProfile other && MemberwiseEquals(other);
        }

        public override int GetHashCode()
        {
            var hashCode = new HashCode();
            // Copies own different collection/appearance instances, while MemberwiseEquals compares their contents.
            // Hash stable value fields rather than collection identities so equal profiles have equal hashes.
            hashCode.Add(Name);
            hashCode.Add(FlavorText);
            hashCode.Add(OocNotes);
            hashCode.Add(HeadshotId);
            hashCode.Add(BloodColor);
            hashCode.Add(Species);
            hashCode.Add(CustomSpeciesName);
            hashCode.Add(Company);
            hashCode.Add(Age);
            hashCode.Add((int)Sex);
            hashCode.Add((int)Gender);
            hashCode.Add(BankBalance); // Frontier
            // Mono start
            foreach (var flag in Flags)
                hashCode.Add(flag);
            foreach (var component in Components)
                hashCode.Add(component);
            foreach (var item in Items)
                hashCode.Add(item);
            // Mono end
            hashCode.Add((int)SpawnPriority);
            hashCode.Add((int)PreferenceUnavailable);
            return hashCode.ToHashCode();
        }

        public void SetLoadout(RoleLoadout loadout)
        {
            _loadouts[loadout.Role.Id] = loadout;
        }

        public HumanoidCharacterProfile WithLoadout(RoleLoadout loadout)
        {
            // Deep copies so we don't modify the DB profile.
            var copied = new Dictionary<string, RoleLoadout>();

            foreach (var proto in _loadouts)
            {
                if (proto.Key == loadout.Role)
                    continue;

                copied[proto.Key] = proto.Value.Clone();
            }

            copied[loadout.Role] = loadout.Clone();
            var profile = Clone();
            profile._loadouts = copied;
            return profile;
        }

        public RoleLoadout GetLoadoutOrDefault(string id, ICommonSession? session, ProtoId<SpeciesPrototype>? species, IEntityManager entManager, IPrototypeManager protoManager)
        {
            if (!_loadouts.TryGetValue(id, out var loadout))
            {
                loadout = new RoleLoadout(id);
                loadout.SetDefault(this, session, protoManager, force: true);
            }

            loadout.SetDefault(this, session, protoManager);
            return loadout;
        }

        public HumanoidCharacterProfile Clone()
        {
            return new HumanoidCharacterProfile(this);
        }
    }
}
