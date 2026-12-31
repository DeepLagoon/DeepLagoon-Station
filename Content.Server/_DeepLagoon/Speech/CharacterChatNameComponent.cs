using Robust.Shared.Network;

namespace Content.Server._DeepLagoon.Speech;

/// <summary>Server-only snapshot on the mind. It survives death, but is never copied with a body.</summary>
[RegisterComponent]
public sealed partial class CharacterChatNameComponent : Component
{
    public NetUserId OwnerId;
    public string CharacterName = "";
    public string Color = "";
}
