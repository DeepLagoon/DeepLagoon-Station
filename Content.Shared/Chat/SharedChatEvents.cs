using Content.Shared.Speech;
using Robust.Shared.Prototypes;
using Content.Shared.Inventory;

namespace Content.Shared.Chat;

/// <summary>
///     This event should be sent everytime an entity talks (Radio, local chat, etc...).
///     The event is sent to both the entity itself, and all clothing (For stuff like voice masks).
/// </summary>
public sealed class TransformSpeakerNameEvent : EntityEventArgs, IInventoryRelayEvent
{
    public SlotFlags TargetSlots { get; } = SlotFlags.WITHOUT_POCKET;
    public EntityUid Sender;
    // A replacement may even use the same name. Only a rank is a purely decorative change.
    private string _voiceName;
    public bool VoiceOverridden { get; private set; }
    public string VoiceName
    {
        get => _voiceName;
        set
        {
            VoiceOverridden = true;
            _voiceName = value;
        }
    }

    public void SetRankedName(string value) => _voiceName = value;

    public ProtoId<SpeechVerbPrototype>? SpeechVerb;
    public bool FromRadio = false; // Mono/Crescent - Chatranks

    public TransformSpeakerNameEvent(EntityUid sender, string name)
    {
        Sender = sender;
        _voiceName = name;
        SpeechVerb = null;
    }
}
