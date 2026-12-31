using System.Linq;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server.Administration.Logs;
using Content.Server.Botany.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Research.Components;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Database;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Verbs;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server.Research.Systems;

/// <summary>Owned by the actual research server, not a synced console or a
/// transferable genetics snapshot. Saved with the server; cleared on stock-knowledge reset.</summary>
[RegisterComponent]
public sealed partial class BotanicalResearchArchiveComponent : Component
{
    [DataField]
    public Dictionary<string, HashSet<EntProtoId>> Submitted = new();

    [DataField]
    public HashSet<string> CompletedProjects = new();
}

internal enum BotanicalSubmissionResult
{
    Accepted,
    InvalidSample,
    Duplicate,
    EnoughSamples,
    AlreadyKnown,
    Unavailable,
}

/// <summary>Real crop specimens pay part of a specific normal research cost.
/// No sample adds research points or produces an item; duplicate species never
/// count, and the original technology research path is left unchanged.</summary>
public sealed partial class BotanicalResearchSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ILocalizationManager _localization = default!;
    [Dependency] private ResearchSystem _research = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _action = default!;
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IAdminLogManager _log = default!;
    [Dependency] private CrashRecoverySystem _recovery = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ResearchServerComponent, InteractUsingEvent>(OnSampleInteract);
        SubscribeLocalEvent<ResearchServerComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<ResearchConsoleComponent, GetVerbsEvent<InteractionVerb>>(OnFundingVerbs);
    }

    private BotanicalResearchProjectPrototype? ProjectFor(EntProtoId species) =>
        _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>()
            .FirstOrDefault(project => project.Species.Contains(species));

    private bool TryGetTechnology(BotanicalResearchProjectPrototype project, out TechnologyPrototype technology)
    {
        if (!_prototypes.TryIndex(project.Technology, out var found) || found.Hidden ||
            found.GenericUnlocks.Count != 0 || project.SamplesRequired <= 0 ||
            project.SamplesRequired > project.Species.Count ||
            project.ReducedCost <= 0 || project.ReducedCost >= found.Cost)
        {
            technology = default!;
            return false;
        }

        technology = found;
        return true;
    }

    private bool TryGetServer(EntityUid server, out TechnologyDatabaseComponent database,
        out ResearchServerComponent points)
    {
        if (TerminatingOrDeleted(server) || EntityManager.IsQueuedForDeletion(server) ||
            !TryComp<TechnologyDatabaseComponent>(server, out var db) ||
            !TryComp<ResearchServerComponent>(server, out var research) ||
            !this.IsPowered(server, EntityManager))
        {
            database = default!;
            points = default!;
            return false;
        }

        database = db;
        points = research;
        return true;
    }

    private int Count(EntityUid server, BotanicalResearchProjectPrototype project)
    {
        return TryComp<BotanicalResearchArchiveComponent>(server, out var archive) &&
               archive.Submitted.TryGetValue(project.ID, out var species)
            ? species.Count(project.Species.Contains)
            : 0;
    }

    private bool AlreadyKnown(EntityUid server, TechnologyDatabaseComponent database,
        BotanicalResearchProjectPrototype project)
    {
        return _research.IsTechnologyUnlocked(server, project.Technology.Id, database) ||
               TryComp<BotanicalResearchArchiveComponent>(server, out var archive) &&
               archive.CompletedProjects.Contains(project.ID);
    }

    private bool ValidHarvest(EntityUid sample, ProduceComponent produce, EntProtoId species)
    {
        // A map/shop item may have the same prototype; only a genuine harvest
        // has the grown marker and its OWNED genetics snapshot.
        if (TerminatingOrDeleted(sample) || EntityManager.IsQueuedForDeletion(sample) ||
            !HasComp<GrownHarvestProductComponent>(sample) ||
            produce.PlantData is not { } snapshot || TerminatingOrDeleted(snapshot) ||
            Transform(snapshot).ParentUid != sample ||
            !HasComp<PlantComponent>(snapshot) ||
            !TryComp<PlantChemicalsComponent>(snapshot, out var chemicals) ||
            !_solutions.TryGetSolution(sample, produce.TargetSolution, out _, out var solution))
            return false;

        var freshness = new FoodFreshnessUseAttemptEvent();
        RaiseLocalEvent(sample, ref freshness);
        if (freshness.Cancelled)
            return false;

        // A plain emptied shell or one filled with water is not a biochemical
        // specimen. Require real characteristic chemistry still in the crop.
        // Blue tomatoes predate speciesOnly on their intrinsic SpaceLube.
        foreach (var (id, amount) in chemicals.Chemicals)
            if ((amount.SpeciesOnly == species ||
                 species.Id == "BlueTomatoPlants" && id.Id == "SpaceLube" && amount.Inherent) &&
                solution.GetTotalPrototypeQuantity(id.Id) >= FixedPoint2.FromCents(10))
                return true;

        return false;
    }

    private void OnSampleInteract(Entity<ResearchServerComponent> server, ref InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<ProduceComponent>(args.Used, out var produce) ||
            produce.PlantProtoId is not { } species || ProjectFor(species) is not { } project)
            return;

        if (!_hands.IsHolding(args.User, args.Used, out _) ||
            !_interaction.InRangeUnobstructed(args.User, server.Owner) ||
            !_action.CanInteract(args.User, server.Owner))
            return;

        args.Handled = true;
        var result = TrySubmitSample(server.Owner, args.Used);
        if (result == BotanicalSubmissionResult.Accepted)
        {
            _log.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.User):player} submitted {species.Id} for {project.ID} at {ToPrettyString(server.Owner)}.");
            _popup.PopupEntity(Loc.GetString("dl-bio-project-submitted",
                ("count", Count(server.Owner, project)), ("required", project.SamplesRequired)), server.Owner, args.User);
            return;
        }

        var failure = result switch
        {
            BotanicalSubmissionResult.Duplicate => "dl-bio-project-duplicate",
            BotanicalSubmissionResult.AlreadyKnown => "dl-bio-project-known",
            BotanicalSubmissionResult.EnoughSamples => "dl-bio-project-ready",
            BotanicalSubmissionResult.Unavailable => "dl-bio-project-unavailable",
            _ => "dl-bio-project-invalid",
        };
        _popup.PopupEntity(Loc.GetString(failure), server.Owner, args.User);
    }

    internal BotanicalSubmissionResult TrySubmitSample(EntityUid server, EntityUid sample)
    {
        if (!TryGetServer(server, out var database, out _) || !_recovery.CanAcceptCriticalChange)
            return BotanicalSubmissionResult.Unavailable;

        if (!TryComp<ProduceComponent>(sample, out var produce) ||
            produce.PlantProtoId is not { } species || ProjectFor(species) is not { } project ||
            !TryGetTechnology(project, out var tech) || !database.SupportedDisciplines.Any(discipline => discipline == tech.Discipline))
            return BotanicalSubmissionResult.InvalidSample;

        if (AlreadyKnown(server, database, project))
            return BotanicalSubmissionResult.AlreadyKnown;

        if (!ValidHarvest(sample, produce, species))
            return BotanicalSubmissionResult.InvalidSample;

        var archive = EnsureComp<BotanicalResearchArchiveComponent>(server);
        if (!archive.Submitted.TryGetValue(project.ID, out var submitted))
            archive.Submitted.Add(project.ID, submitted = new());

        if (submitted.Contains(species))
            return BotanicalSubmissionResult.Duplicate;
        if (Count(server, project) >= project.SamplesRequired)
            return BotanicalSubmissionResult.EnoughSamples;

        // Claim the physical specimen BEFORE registering it. Neither a second
        // click nor a same-tick seed extraction can process a queued item.
        if (!TryQueueDel(sample))
            return BotanicalSubmissionResult.InvalidSample;

        submitted.Add(species);
        // Existing crash journal records physical consumption even though the
        // research balance did not change. There is no positive RP payout.
        _recovery.ResearchDiskUploaded(sample, server);
        return BotanicalSubmissionResult.Accepted;
    }

    private void OnExamine(Entity<ResearchServerComponent> server, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !TryComp<TechnologyDatabaseComponent>(server, out var database))
            return;
        foreach (var project in _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>())
        {
            if (!TryGetTechnology(project, out var tech) || !database.SupportedDisciplines.Any(discipline => discipline == tech.Discipline) ||
                AlreadyKnown(server, database, project))
                continue;
            var names = project.Species.Select(species =>
            {
                if (_prototypes.TryIndex(species, out var entity) &&
                    entity.TryComp<PlantDataComponent>(out var data, Factory) &&
                    _localization.TryGetString(data.Name, out var name))
                    return name;
                return Loc.GetString("dl-bio-project-unknown-species");
            });
            args.PushMarkup(Loc.GetString("dl-bio-project-examine",
                ("name", Loc.GetString(tech.Name)), ("count", Count(server.Owner, project)),
                ("required", project.SamplesRequired), ("cost", project.ReducedCost), ("normal", tech.Cost),
                ("species", string.Join(", ", names))));
        }
    }

    private void OnFundingVerbs(Entity<ResearchConsoleComponent> ent, ref GetVerbsEvent<InteractionVerb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !CanUseConsole(ent.Owner, user, out var server) ||
            !TryGetServer(server, out var database, out var points))
            return;

        foreach (var project in _prototypes.EnumeratePrototypes<BotanicalResearchProjectPrototype>())
        {
            if (!TryGetTechnology(project, out var tech) || AlreadyKnown(server, database, project) ||
                Count(server, project) < project.SamplesRequired ||
                !_research.IsTechnologyAvailable(database, tech) || points.Points < project.ReducedCost)
                continue;

            args.Verbs.Add(new InteractionVerb
            {
                Text = Loc.GetString("dl-bio-project-complete-verb",
                    ("name", Loc.GetString(tech.Name)), ("cost", project.ReducedCost),
                    ("server", points.ServerName), ("serverId", points.Id)),
                // Networked verb matching regenerates the available verbs and compares
                // their text/identity; a closure alone cannot bind an old menu entry to
                // its original server. A static icon avoids trying to render a server
                // entity which might not currently be in this player's PVS.
                IconEntity = GetNetEntity(server),
                Icon = new SpriteSpecifier.Rsi(new ResPath("/Textures/Structures/Machines/server.rsi"), "server"),
                Act = () =>
                {
                    if (!CanUseConsole(ent.Owner, user, out var currentServer) || currentServer != server ||
                        !TryCompleteProject(currentServer, project, user))
                        return;

                    _research.SyncClientWithServer(ent.Owner);
                    _popup.PopupEntity(Loc.GetString("dl-bio-project-completed", ("name", Loc.GetString(tech.Name))),
                        ent.Owner, user);
                }
            });
        }
    }

    private bool CanUseConsole(EntityUid console, EntityUid user, out EntityUid server)
    {
        server = default;
        if (TerminatingOrDeleted(console) || !this.IsPowered(console, EntityManager) ||
            !_action.CanInteract(user, console) || !_interaction.InRangeUnobstructed(user, console) ||
            TryComp<AccessReaderComponent>(console, out var reader) && !_access.IsAllowed(user, console, reader) ||
            !_research.TryGetClientServer(console, out var serverUid, out _))
            return false;

        server = serverUid.Value;
        return true;
    }

    internal bool TryCompleteProject(EntityUid server, BotanicalResearchProjectPrototype project, EntityUid user)
    {
        // The menu can remain open across a prototype hot reload. Resolve the
        // live definition before pricing, rather than trusting its old closure.
        if (!_prototypes.TryIndex<BotanicalResearchProjectPrototype>(project.ID, out var current))
            return false;
        project = current;
        if (!TryGetServer(server, out var database, out var points) || !_recovery.CanAcceptCriticalChange ||
            !TryGetTechnology(project, out var tech) || AlreadyKnown(server, database, project) ||
            Count(server, project) < project.SamplesRequired || !_research.IsTechnologyAvailable(database, tech) ||
            points.Points < project.ReducedCost ||
            !TryComp<BotanicalResearchArchiveComponent>(server, out var archive))
            return false;

        // Seal and debit BEFORE unlocking. No RP is ever created; a mirrored
        // technology database and a completed server cannot fund the same tech twice.
        archive.CompletedProjects.Add(project.ID);
        _research.ModifyServerPoints(server, -project.ReducedCost, points);
        _research.AddTechnology(server, tech, database);
        _research.UpdateTechnologyCards(server, database);
        _log.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(user):player} funded {project.ID} ({tech.ID}) with botanical evidence and {project.ReducedCost} points at {ToPrettyString(server)}.");
        return true;
    }
}
