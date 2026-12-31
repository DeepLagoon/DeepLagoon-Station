using Content.Server._DeepLagoon.Speech;
using Content.Shared._DeepLagoon.DiscordLink;
using Content.Shared._DeepLagoon.Speech;
using Content.Shared.Chat;
using Content.Shared.IdentityManagement;
using Content.Shared.Mind;
using Content.Shared.Preferences;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Utility;

namespace Content.Server.Chat.Systems;

public sealed partial class ChatSystem
{
    [Dependency] private SharedDiscordBoostSystem _nameSupporters = default!;
    [Dependency] private SharedMindSystem _nameMinds = default!;

    public void CaptureChatName(EntityUid mind, NetUserId owner, HumanoidCharacterProfile profile)
    {
        if (!SpeechBarkSettings.IsNameColor(profile.SpeechBarks.ChatNameColor))
            return;

        var snapshot = EnsureComp<CharacterChatNameComponent>(mind);
        snapshot.OwnerId = owner;
        snapshot.CharacterName = profile.Name;
        snapshot.Color = profile.SpeechBarks.ChatNameColor;
    }

    /// <summary>
    /// Decorate only the actual name passed to the localized template. Never publish a persistent
    /// identifying color on the body or look it up by visible name. Radio has no client-side sender.
    /// </summary>
    internal string ColorSpeaker(EntityUid source, string escaped, TransformSpeakerNameEvent? voice = null)
    {
        if (voice?.VoiceOverridden == true ||
            !TryComp<ActorComponent>(source, out var actor) ||
            !_nameMinds.TryGetMind(actor.PlayerSession, out var mindId, out var mind) ||
            mind.CurrentEntity != source ||
            !TryComp<CharacterChatNameComponent>(mindId, out var snapshot) ||
            snapshot.OwnerId != actor.PlayerSession.UserId ||
            snapshot.CharacterName != Name(source) ||
            Identity.Name(source, EntityManager) != snapshot.CharacterName ||
            !_nameSupporters.CanCustomizeChatName(actor.PlayerSession))
            return escaped;

        var name = FormattedMessage.EscapeText(snapshot.CharacterName);
        if (name.Length == 0 || !escaped.EndsWith(name, StringComparison.Ordinal))
            return escaped;

        // A rank prefix stays in the channel color. Both radio language variants reuse this token.
        return escaped[..^name.Length] + $"[ChatName={snapshot.Color}]{name}[/ChatName]";
    }
}
