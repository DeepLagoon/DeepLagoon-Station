using Robust.Shared.Configuration;

namespace Content.Server.Shuttles.Systems;

[CVarDefs]
public static class ShuttleTransitionCVars
{
    /// <summary>Budget between complete FTL transitions; zero restores unlimited dispatch.</summary>
    public static readonly CVarDef<float> BudgetMs = CVarDef.Create("shuttle.ftl_transition_budget_ms", 4f, CVar.SERVERONLY);
}
