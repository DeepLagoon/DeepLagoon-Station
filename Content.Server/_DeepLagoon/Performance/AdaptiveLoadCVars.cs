using Robust.Shared.Configuration;

namespace Content.Server._DeepLagoon.Performance;

[CVarDefs]
public sealed class AdaptiveLoadCVars
{
    public static readonly CVarDef<bool> Enabled = CVarDef.Create("adaptive_load.enabled", false, CVar.SERVERONLY);
    public static readonly CVarDef<int> MaximumLevel = CVarDef.Create("adaptive_load.max_level", 5, CVar.SERVERONLY);
    public static readonly CVarDef<int> ForcedLevel = CVarDef.Create("adaptive_load.forced_level", -1, CVar.SERVERONLY);
    public static readonly CVarDef<float> DegradeSeconds = CVarDef.Create("adaptive_load.degrade_seconds", 2f, CVar.SERVERONLY);
    public static readonly CVarDef<float> RecoverSeconds = CVarDef.Create("adaptive_load.recover_seconds", 20f, CVar.SERVERONLY);
    public static readonly CVarDef<float> ActiveRadius = CVarDef.Create("adaptive_load.active_radius", 96f, CVar.SERVERONLY);
    public static readonly CVarDef<float> MinimumPvsRange = CVarDef.Create("adaptive_load.minimum_pvs_range", 18f, CVar.SERVERONLY);
    public static readonly CVarDef<float> MaximumQueueWait = CVarDef.Create("adaptive_load.max_queue_wait", 30f, CVar.SERVERONLY);
}
