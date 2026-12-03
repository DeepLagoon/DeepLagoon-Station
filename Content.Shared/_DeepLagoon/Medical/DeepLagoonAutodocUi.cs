using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.Medical;

[Serializable, NetSerializable]
public enum DeepLagoonAutodocUiKey : byte { Key }

[Serializable, NetSerializable]
public sealed record DeepLagoonAutodocProgress(
    string[] Queue, string? Step, int StepNumber, TimeSpan StartedAt, TimeSpan Duration);

[Serializable, NetSerializable]
public sealed class DeepLagoonAutodocUiState(int revision, string status, bool ready, string[] choices,
    DeepLagoonAutodocProgress? progress = null)
    : BoundUserInterfaceState
{
    public readonly int Revision = revision;
    public readonly string Status = status;
    public bool Busy => Progress != null;
    public readonly bool Ready = ready;
    public readonly string[] Choices = choices;
    public readonly DeepLagoonAutodocProgress? Progress = progress;
}

[Serializable, NetSerializable]
public sealed class DeepLagoonAutodocRefreshMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class DeepLagoonAutodocRunMessage(int revision, int[] choices, bool automatic = false) : BoundUserInterfaceMessage
{
    public readonly int Revision = revision;
    public readonly int[] Choices = choices;
    public readonly bool Automatic = automatic;
}

[Serializable, NetSerializable]
public sealed class DeepLagoonAutodocStopMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class DeepLagoonAutodocStorageMessage : BoundUserInterfaceMessage;
