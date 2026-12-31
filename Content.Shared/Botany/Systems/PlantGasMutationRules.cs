using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Atmos;

namespace Content.Shared.Botany.Systems;

/// <summary>Ordinary atmospheric mutations: bounded emission, native consumption and
/// a reversible mutation of one gene. No artificial pairing or symbiosis state.</summary>
public static class PlantGasMutationRules
{
    private static readonly Gas[] Pool =
    [
        Gas.Oxygen, Gas.Nitrogen, Gas.CarbonDioxide, Gas.Plasma, Gas.Tritium,
        Gas.WaterVapor, Gas.Ammonia, Gas.NitrousOxide, Gas.Frezon, Gas.BZ,
        Gas.Healium, Gas.Nitrium, Gas.Pluoxium, Gas.Smoke
    ];

    public static float Cap(Gas gas) => gas switch
    {
        Gas.Oxygen or Gas.Nitrogen or Gas.CarbonDioxide or Gas.WaterVapor or
        Gas.Ammonia or Gas.Smoke or Gas.NitrousOxide => 25f,
        Gas.Plasma or Gas.Pluoxium or Gas.Tritium => 10f,
        Gas.Frezon or Gas.BZ => 5f,
        Gas.Healium => 2.5f,
        Gas.Nitrium => 1.25f,
        _ => 0f
    };

    // Preserve the native dependence on potency and number of emitted gases, but
    // eliminate the forced minimum and integer rounding (fractional ceilings are real).
    public static float Emit(Gas gas, float amount, float potency, int count)
    {
        if (!float.IsFinite(amount) || !float.IsFinite(potency) || amount <= 0 ||
            potency <= 0 || count <= 0)
            return 0f;
        return (float)Math.Min(Cap(gas), (double)amount * potency / count);
    }

    /// <summary>At empty state add a new gene; otherwise the caller chooses add vs
    /// alteration and the sign independently. Choose uniformly among eligible gases.</summary>
    public static bool Mutate(Dictionary<Gas,float> gases, bool exude, float amount,
        bool add, bool increase, Func<int,int> pick)
    {
        if (!float.IsFinite(amount) || amount <= 0f)
            return false;
        add |= gases.Count == 0;
        var choices = Pool.Where(gas => gases.ContainsKey(gas) != add).ToArray();
        if (choices.Length == 0)
            return false;
        var gas = choices[pick(choices.Length)];
        var limit = exude ? Cap(gas) / 100f : float.MaxValue;
        if (add)
        {
            gases.Add(gas, Math.Min(amount, limit));
            return true;
        }

        var old = gases[gas];
        var next = (float)Math.Clamp((double)old + (increase ? amount : -amount), 0d, limit);
        if (!float.IsFinite(next))
            return false;
        if (next <= 0f)
            return gases.Remove(gas);
        if (next == old)
            return false;
        gases[gas] = next;
        return true;
    }
}
