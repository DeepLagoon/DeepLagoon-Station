using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.PersonalStorage;

[Serializable, NetSerializable]
public enum PersonalStorageUiKey : byte { Key }

[Serializable, NetSerializable]
public sealed class PersonalStorageAction(string action, Guid request = default, Guid item = default, int page = 0) : BoundUserInterfaceMessage
{
    public readonly string Action = action;
    public readonly Guid Request = request;
    public readonly Guid Item = item;
    public readonly int Page = page;
}

/// <summary>Private paged metadata only. Entity YAML is never placed in a UI/network component state.</summary>
[Serializable, NetSerializable]
public sealed class PersonalStorageUpdate : BoundUserInterfaceMessage
{
    public int Capacity = 50, Count, Page, Pages = 1;
    public bool Busy, Available;
    public Guid ExpandToken;
    public string Message = "";
    public List<PersonalStorageItemView> Items = [];
}

[Serializable, NetSerializable]
public sealed record PersonalStorageItemView(Guid Id, string Prototype, string Name, int Quantity, bool Busy);
