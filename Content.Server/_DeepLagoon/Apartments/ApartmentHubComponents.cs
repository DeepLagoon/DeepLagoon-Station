namespace Content.Server._DeepLagoon.Apartments;

/// <summary>A residential hub uses gates instead of the public shuttle route.</summary>
[RegisterComponent]
public sealed partial class ApartmentHubComponent : Component;

[RegisterComponent]
public sealed partial class ApartmentHubElevatorComponent : Component
{
    [DataField(required: true)] public string Group = "";
}

/// <summary>Station endpoints are mapped explicitly; player ID cards never select a destination.</summary>
[RegisterComponent]
public sealed partial class ApartmentHubGateComponent : Component
{
    [DataField(required: true)] public string Group = "";
    [DataField] public bool Station;
    [DataField] public string Route = "";
    [DataField] public List<string> Companies = new();
    [DataField] public List<string> Jobs = new();
}
