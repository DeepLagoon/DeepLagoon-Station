using System;
using System.Collections.Generic;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class FactionEconomyComponent : Component
{
    [DataField] public Dictionary<string, int> Stock = new();
    [DataField] public Dictionary<string, int> TargetStock = new();
    [DataField] public Dictionary<string, float> BasePrices = new();
    [DataField] public Dictionary<string, int> MaxStock = new();
    [DataField] public float AntiExploitSpread = 0.65f;
    [DataField] public float PriceExponent = 0.75f;
    [DataField] public float MinPrice = 1f;
    [DataField] public TimeSpan UpdateInterval = TimeSpan.FromSeconds(30);
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextUpdateTime;
    [DataField] public float Credits = 10000f;
    [DataField] public HashSet<string> BuyWhitelist = new();
}
