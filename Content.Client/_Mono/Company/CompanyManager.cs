using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Company;
using Robust.Client.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Company;

public sealed partial class CompanyManager : ICompanyMembership
{
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    private HashSet<ProtoId<CompanyPrototype>> _whitelist = new();

    public void Initialize()
    {
        _net.RegisterNetMessage<MsgCompanyWhitelist>(OnWhitelistMsg);
        _net.Disconnect += (_, _) => _whitelist.Clear();
    }

    private void OnWhitelistMsg(MsgCompanyWhitelist msg)
    {
        _whitelist = msg.Whitelist;
    }

    public bool IsPlayerWhitelisted(ProtoId<CompanyPrototype> company)
    {
        return _whitelist.Contains(company);
    }

    bool ICompanyMembership.IsMember(NetUserId player, ProtoId<CompanyPrototype> company)
        => _players.LocalSession?.UserId == player && IsPlayerWhitelisted(company);

    public bool IsAllowed(ProtoId<CompanyPrototype> company)
        => _proto.TryIndex(company, out var prototype) &&
           (!prototype.RequiresMembership(_config.GetCVar(MonoCVars.CompanyWhitelist)) || IsPlayerWhitelisted(company));
}
