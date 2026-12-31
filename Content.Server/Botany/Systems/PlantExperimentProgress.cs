namespace Content.Server.Botany.Systems;

/// <summary>Runtime-only progress; never copied to a seed or inherited by a species.</summary>
internal sealed class PlantExperimentProgress
{
    public TimeSpan? Started { get; private set; }
    public int Consumed { get; private set; }
    public int StressCycles { get; private set; }
    public int Recoveries { get; private set; }
    private bool _recoveryArmed;
    public bool RecoveryArmed => _recoveryArmed;
    private float? _recoveryEndurance;

    public void Observe(bool condition, TimeSpan now)
    {
        if (!condition)
        {
            Started = null;
            Consumed = 0;
            StressCycles = 0;
            return;
        }
        Started ??= now;
    }

    // Exposure measures actual simulation time: paused plants do not grow
    // or undergo stress, just as their native PlantHolder clocks are paused.
    public void OffsetPausedTime(TimeSpan paused)
    {
        if (Started is { } started)
            Started = started + paused;
    }

    public void Consume() => Consumed++;
    public void Stress() => StressCycles++;
    public void Recovery(float health, float endurance, float low, float high)
    {
        // Changing the denominator cannot count as healing. Keep completed
        // recoveries, but require a new low-health observation at the new maximum.
        if (!float.IsFinite(health) || !float.IsFinite(endurance) || endurance <= 0f)
        {
            _recoveryArmed = false;
            _recoveryEndurance = null;
            return;
        }
        if (_recoveryEndurance != endurance)
        {
            _recoveryArmed = false;
            _recoveryEndurance = endurance;
        }
        var fraction = health / endurance;
        if (fraction < low)
            _recoveryArmed = true;
        else if (_recoveryArmed && fraction > high)
        {
            Recoveries++;
            _recoveryArmed = false;
        }
    }

    public bool Elapsed(TimeSpan now, float seconds) =>
        Started is { } start && now - start >= TimeSpan.FromSeconds(seconds);

    // Baseline H=100 -> 18. Even the best native natural regeneration (two
    // rolls, each <= 2) and five Dylovene units per cycle cannot offset the
    // damage for twelve cycles; a second treatment can make survival possible.
    public static float HyperzineDamage(float endurance, float naturalRecoveryMultiplier) =>
        MathF.Ceiling(endurance / 12f) + 5f + 4f * MathF.Max(1f, naturalRecoveryMultiplier);
}
