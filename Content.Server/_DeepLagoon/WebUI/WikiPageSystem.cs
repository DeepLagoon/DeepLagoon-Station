using Content.Shared._DeepLagoon.WebUI;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.WebUI;

public sealed partial class WikiPageSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    private const string TransferRelay = "transfer.relay_address";

    public override void Initialize()
    {
        base.Initialize();
        // Stock servers do not register the transfer relay setting.
        if (_cfg.IsCVarRegistered(TransferRelay))
            _cfg.OnValueChanged<string>(TransferRelay, SetRelay, true);
    }

    public override void Shutdown()
    {
        if (_cfg.IsCVarRegistered(TransferRelay))
            _cfg.UnsubValueChanged<string>(TransferRelay, SetRelay);
        base.Shutdown();
    }

    private void SetRelay(string address) => _cfg.SetCVar(CCVars.WikiRelayAddress, address);

    /// <summary>Opens an explicitly configured document, always in the guidebook window.</summary>
    public void OpenPage(ICommonSession session, ProtoId<WikiPagePrototype> page)
    {
        if (_prototypes.HasIndex(page))
            RaiseNetworkEvent(new OpenWikiPageEvent(page), session.Channel);
    }
}
