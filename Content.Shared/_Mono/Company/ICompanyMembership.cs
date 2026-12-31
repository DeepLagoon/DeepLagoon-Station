using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Company;

/// <summary>Account membership for character validation, including imported profiles.</summary>
public interface ICompanyMembership
{
    bool IsMember(NetUserId player, ProtoId<CompanyPrototype> company);
}
