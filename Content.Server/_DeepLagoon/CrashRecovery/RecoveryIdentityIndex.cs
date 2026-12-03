namespace Content.Server._DeepLagoon.CrashRecovery;

/// <summary>One pass over durable snapshots, instead of a full text scan for every recovery row.</summary>
public static class RecoveryIdentityIndex
{
    public static void Collect(string snapshot, HashSet<Guid> identities)
    {
        var text = snapshot.AsSpan();
        for (var i = 0; i + 36 <= text.Length; i++)
        {
            if (text[i + 8] != '-' || text[i + 13] != '-' || text[i + 18] != '-' || text[i + 23] != '-' ||
                !Guid.TryParseExact(text.Slice(i, 36), "D", out var identity)) continue;
            identities.Add(identity);
            i += 35;
        }
    }
}
