using Content.IntegrationTests.Pair;
using Content.Server._DeepLagoon.Bitrunning;
using Content.Shared._DeepLagoon.Bitrunning;
using Robust.Shared.GameObjects;
using Robust.Shared.Player;

namespace Content.IntegrationTests.Tests._DeepLagoon;

internal static class BitrunTestWait
{
    public static Task Avatar(TestPair pair, ICommonSession session, EntityUid body) =>
        Until(pair, () => session.AttachedEntity is { } attached && attached != body
            && pair.Server.EntMan.HasComponent<BitrunAvatarComponent>(attached), "The prepared domain did not admit the player.");

    public static async Task Until(TestPair pair, Func<bool> condition, string message, int maxTicks = 9000)
    {
        for (var tick = 0; tick < maxTicks; tick += 5)
        {
            var ready = false;
            await pair.Server.WaitAssertion(() => ready = condition());
            if (ready) return;
            await pair.RunTicksSync(5);
        }
        Assert.Fail(message);
    }
}
