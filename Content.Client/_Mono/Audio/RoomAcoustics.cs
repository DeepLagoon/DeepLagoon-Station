using Robust.Shared.Audio;
using Robust.Shared.Audio.Effects;

namespace Content.Goobstation.Client.Audio;

internal readonly record struct RoomAcoustics(string Preset, float Gain, float Decay, float Delay)
{
    internal static RoomAcoustics Measure(float width, float length, float meanPath, float enclosure)
    {
        if (enclosure <= 0f || width <= 0f || length <= 0f)
            return default;

        var narrow = MathF.Min(width, length);
        var span = MathF.Sqrt(width * length);
        var corridor = narrow <= 5 && MathF.Max(width, length) >= 2.5f * narrow;
        var preset = corridor ? "Hallway" : span switch
        {
            < 6f => "Room",
            < 12f => "Hallway",
            < 20f => "Auditorium",
            < 30f => "ConcertHall",
            _ => "Hangar",
        };

        // В длинном коридоре боковые стены дают ранние отражения даже при открытом торце.
        var path = corridor ? narrow : meanPath;
        var delay = Math.Clamp(path / 343f, 0.002f, 0.1f);
        var gain = Math.Clamp(span / 16f, 0.18f, 1f) * enclosure;
        var decay = Math.Clamp(path * 0.12f, 0.25f, 4f) * (0.4f + 0.6f * enclosure);
        return new(preset, gain, decay, delay);
    }

    internal ReverbProperties Apply(AudioPresetPrototype preset) => new()
    {
        Density = preset.Density,
        Diffusion = preset.Diffusion,
        Gain = preset.Gain * Gain,
        GainHF = preset.GainHF,
        GainLF = preset.GainLF,
        DecayTime = Math.Min(Decay, preset.DecayTime),
        DecayHFRatio = preset.DecayHFRatio,
        DecayLFRatio = preset.DecayLFRatio,
        ReflectionsGain = preset.ReflectionsGain,
        ReflectionsDelay = Delay,
        LateReverbGain = preset.LateReverbGain,
        LateReverbDelay = preset.LateReverbDelay,
        EchoTime = preset.EchoTime,
        EchoDepth = preset.EchoDepth,
        ModulationTime = preset.ModulationTime,
        ModulationDepth = preset.ModulationDepth,
        AirAbsorptionGainHF = preset.AirAbsorptionGainHF,
        HFReference = preset.HFReference,
        LFReference = preset.LFReference,
        RoomRolloffFactor = preset.RoomRolloffFactor,
        DecayHFLimit = preset.DecayHFLimit,
    };

    internal static ReverbProperties Blend(ReverbProperties from, ReverbProperties to, float t)
    {
        if (t >= 1f)
            return to;

        float Mix(float a, float b) => a + (b - a) * t;
        return to with
        {
            Density = Mix(from.Density, to.Density),
            Diffusion = Mix(from.Diffusion, to.Diffusion),
            Gain = Mix(from.Gain, to.Gain),
            GainHF = Mix(from.GainHF, to.GainHF),
            GainLF = Mix(from.GainLF, to.GainLF),
            DecayTime = Mix(from.DecayTime, to.DecayTime),
            DecayHFRatio = Mix(from.DecayHFRatio, to.DecayHFRatio),
            DecayLFRatio = Mix(from.DecayLFRatio, to.DecayLFRatio),
            ReflectionsGain = Mix(from.ReflectionsGain, to.ReflectionsGain),
            ReflectionsDelay = Mix(from.ReflectionsDelay, to.ReflectionsDelay),
            LateReverbGain = Mix(from.LateReverbGain, to.LateReverbGain),
            LateReverbDelay = Mix(from.LateReverbDelay, to.LateReverbDelay),
        };
    }
}
