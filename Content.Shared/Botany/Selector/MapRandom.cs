namespace Content.Shared.Botany.Selector.Map;

// Private deterministic stream per call. Overflow is part of the algorithm.
internal sealed class MapRandom
{
    private ulong _state;

    public MapRandom(string roundSeed, string speciesId)
    {
        const ulong offset = 14695981039346656037UL;
        _state = AppendString(AppendString(offset, roundSeed), speciesId);
    }

    // FNV-1a over the length (32-bit little endian) and UTF-16LE code units.
    private static ulong AppendString(ulong hash, string value)
    {
        static ulong Add(ulong h, int b) => unchecked((h ^ (byte)b) * 1099511628211UL);

        for (int shift = 0; shift < 32; shift += 8)
            hash = Add(hash, value.Length >> shift);
        foreach (char ch in value)
        {
            hash = Add(hash, ch);
            hash = Add(hash, ch >> 8);
        }
        return hash;
    }

    private ulong NextUInt64()
    {
        unchecked
        {
            ulong z = _state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    public int Next(int exclusiveMax)
    {
        ulong bound = (ulong)exclusiveMax;
        ulong threshold = unchecked(0UL - bound) % bound;
        ulong sample;
        do sample = NextUInt64(); while (sample < threshold);
        return (int)(sample % bound);
    }

    public void Shuffle<T>(IList<T> items)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
