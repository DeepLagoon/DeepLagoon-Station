using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Preferences.Managers;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class BankBalanceCacheTests
{
    [Test]
    public async Task ConfirmedBalanceOnlyUpdatesTheExactCachedCharacterAndRetainsProfileData()
    {
        await using var pair=await PoolManager.GetServerClient(new PoolSettings { Destructive=true, InLobby=true });
        await pair.Server.WaitAssertion(()=>
        {
            var prefs=pair.Server.ResolveDependency<IServerPreferencesManager>();
            var user=pair.Server.PlayerMan.Sessions.Single().UserId;
            var before=prefs.GetPreferences(user);
            var slot=before.SelectedCharacterIndex;
            var profile=(HumanoidCharacterProfile)before.Characters[slot];
            var originalBalance=profile.BankBalance;
            Assert.That(prefs.TryUpdateCachedBankBalance(user,slot,profile.Clone(),12345),Is.False,"An equivalent external profile is not trusted.");
            Assert.That(prefs.TryUpdateCachedBankBalance(user,slot,profile,-1),Is.False);
            Assert.That(prefs.TryUpdateCachedBankBalance(user,-1,profile,12345),Is.False);
            Assert.That(prefs.TryUpdateCachedBankBalance(user,slot+100,profile,12345),Is.False);
            Assert.That(prefs.TryUpdateCachedBankBalance(user,slot,profile,12345),Is.True);
            var after=prefs.GetPreferences(user);
            var updated=(HumanoidCharacterProfile)after.Characters[slot];
            Assert.That(updated,Is.Not.SameAs(profile));
            Assert.That(updated.BankBalance,Is.EqualTo(12345));
            Assert.That(updated.WithBankBalance(profile.BankBalance),Is.EqualTo(profile));
            Assert.That(profile.BankBalance,Is.EqualTo(originalBalance));
            Assert.That(after.SelectedCharacterIndex,Is.EqualTo(before.SelectedCharacterIndex));
            Assert.That(prefs.TryUpdateCachedBankBalance(user,slot,profile,999),Is.False,"A stale reference cannot replace a new cached profile.");
            Assert.That(((HumanoidCharacterProfile)prefs.GetPreferences(user).Characters[slot]).BankBalance,Is.EqualTo(12345));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ConfirmedBalanceAvoidsRevalidatingUnchangedLoadouts()
    {
        await using var pair=await PoolManager.GetServerClient(new PoolSettings { Destructive=true, InLobby=true });
        await pair.Server.WaitAssertion(()=>
        {
            var prefs=pair.Server.ResolveDependency<IServerPreferencesManager>();
            var user=pair.Server.PlayerMan.Sessions.Single().UserId;
            var slot=prefs.GetPreferences(user).SelectedCharacterIndex;
            var seeded=((HumanoidCharacterProfile)prefs.GetPreferences(user).Characters[slot]).Clone();
            foreach(var role in pair.Server.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<RoleLoadoutPrototype>().Take(12))
                seeded.SetLoadout(new RoleLoadout(role.ID));
            prefs.SetProfile(user,slot,seeded,persist:false).GetAwaiter().GetResult();
            HumanoidCharacterProfile Current()=>(HumanoidCharacterProfile)prefs.GetPreferences(user).Characters[slot];
            // Warm both paths before measuring; this is a same-process allocation comparison, not a TPS benchmark.
            prefs.SetProfile(user,slot,Current().WithBankBalance(10000),persist:false).GetAwaiter().GetResult();
            Assert.That(prefs.TryUpdateCachedBankBalance(user,slot,Current(),10001),Is.True);
            var start=GC.GetAllocatedBytesForCurrentThread();
            var clock=Stopwatch.StartNew();
            for(var i=0;i<3;i++)prefs.SetProfile(user,slot,Current().WithBankBalance(11000+i),persist:false).GetAwaiter().GetResult();
            var baselineMs=clock.Elapsed.TotalMilliseconds;
            var baselineBytes=GC.GetAllocatedBytesForCurrentThread()-start;
            start=GC.GetAllocatedBytesForCurrentThread(); clock.Restart();
            for(var i=0;i<3;i++)Assert.That(prefs.TryUpdateCachedBankBalance(user,slot,Current(),12000+i),Is.True);
            var fastMs=clock.Elapsed.TotalMilliseconds;
            var fastBytes=GC.GetAllocatedBytesForCurrentThread()-start;
            Assert.That(Current().BankBalance,Is.EqualTo(12002));
            Assert.That(fastBytes,Is.LessThan(baselineBytes),"Unchanged loadouts must not be revalidated during a confirmed balance update.");
            TestContext.Out.WriteLine($"Cached balance comparison, 3 updates: full={baselineMs:F3} ms/{baselineBytes} bytes; confirmed={fastMs:F3} ms/{fastBytes} bytes.");
        });
        await pair.CleanReturnAsync();
    }
}
