using Robust.Shared.Configuration;

namespace Content.Shared.CCVar;

public sealed partial class CCVars
{
    /// <summary>
    ///     Whether or not world generation is enabled.
    /// </summary>
    public static readonly CVarDef<bool> WorldgenEnabled =
        CVarDef.Create("worldgen.enabled", true, CVar.SERVERONLY); // Frontier: true

    /// <summary>
    ///     The worldgen config to use.
    /// </summary>
    public static readonly CVarDef<string> WorldgenConfig =
        CVarDef.Create("worldgen.worldgen_config", "MonoDefault", CVar.SERVERONLY); // Mono: Default<MonoDefault

    /// <summary>
    ///     Chunk load radius around active players (world chunks, 128 units each).
    /// </summary>
    public static readonly CVarDef<int> WorldgenPlayerLoadRadius =
        CVarDef.Create("worldgen.player_load_radius", 5, CVar.SERVERONLY);

    /// <summary>
    ///     Chunk load radius around ghosts/minds without a live body focus.
    /// </summary>
    public static readonly CVarDef<int> WorldgenGhostLoadRadius =
        CVarDef.Create("worldgen.ghost_load_radius", 2, CVar.SERVERONLY);

    /// <summary>
    ///     Extra seconds of movement to preload in the travel direction.
    /// </summary>
    public static readonly CVarDef<float> WorldgenVelocityLookaheadSeconds =
        CVarDef.Create("worldgen.velocity_lookahead_seconds", 1f, CVar.SERVERONLY);

    /// <summary>
    ///     Biome chunk load radius around players (biome chunks, 8 tiles each). 0 uses NetMaxUpdateRange.
    /// </summary>
    public static readonly CVarDef<int> BiomeLoadRadiusChunks =
        CVarDef.Create("worldgen.biome_load_radius_chunks", 6, CVar.SERVERONLY);

    /// <summary>
    ///     Enables periodic autosave for entities with WorldAutosaveComponent.
    /// </summary>
    public static readonly CVarDef<bool> WorldAutosaveEnabled =
        CVarDef.Create("worldgen.autosave_enabled", false, CVar.SERVERONLY);

    /// <summary>
    ///     Autosave interval in minutes.
    /// </summary>
    public static readonly CVarDef<float> WorldAutosaveIntervalMinutes =
        CVarDef.Create("worldgen.autosave_interval_minutes", 10f, CVar.SERVERONLY);

    /// <summary>
    ///     How many autosave backups to keep per world entity.
    /// </summary>
    public static readonly CVarDef<int> WorldAutosaveBackups =
        CVarDef.Create("worldgen.autosave_backups", 5, CVar.SERVERONLY);

    /// <summary>
    ///     Enables full round snapshot saves (maps/grids) for crash recovery.
    /// </summary>
    public static readonly CVarDef<bool> RoundSaveEnabled =
        CVarDef.Create("worldgen.roundsave_enabled", true, CVar.SERVERONLY);

    /// <summary>
    ///     Round snapshot interval in minutes.
    /// </summary>
    public static readonly CVarDef<float> RoundSaveIntervalMinutes =
        CVarDef.Create("worldgen.roundsave_interval_minutes", 2f, CVar.SERVERONLY);

    /// <summary>
    ///     How many round snapshot backups to keep.
    /// </summary>
    public static readonly CVarDef<int> RoundSaveBackups =
        CVarDef.Create("worldgen.roundsave_backups", 5, CVar.SERVERONLY);

    /// <summary>
    ///     Automatically load the latest round snapshot after an unclean shutdown.
    /// </summary>
    public static readonly CVarDef<bool> RoundSaveRestoreOnCrash =
        CVarDef.Create("worldgen.roundsave_restore_on_crash", true, CVar.SERVERONLY);
}
