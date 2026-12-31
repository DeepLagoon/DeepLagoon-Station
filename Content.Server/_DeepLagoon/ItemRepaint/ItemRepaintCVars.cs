using Robust.Shared.Configuration;

namespace Content.Server._DeepLagoon.ItemRepaint;

[CVarDefs]
public static class ItemRepaintCVars
{
    /// <summary>Authenticated account UUID allowed to repaint the standard Mk32. Empty disables the grant.</summary>
    public static readonly CVarDef<string> Mk32Account =
        CVarDef.Create("item_repaint.mk32_account", "", CVar.SERVERONLY | CVar.CONFIDENTIAL);
}
