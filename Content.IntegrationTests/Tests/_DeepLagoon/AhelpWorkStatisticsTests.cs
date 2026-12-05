using System;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._DeepLagoon.Ahelp;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class AhelpWorkStatisticsTests : InteractionTest
{
    [Test]
    public async Task RelayExportsVerdictCountsWithoutMessagesAndExplicitlyCountsUnlinkedAuthors()
    {
        Task<object> response = null!;
        await Server.WaitAssertion(() =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var system = SEntMan.System<AhelpSystem>();
            var store = (AhelpStore)typeof(AhelpSystem).GetProperty("Store", flags)!.GetValue(system)!;
            store.ImportWork([new(Guid.NewGuid(), Guid.NewGuid(), 3, AhelpStore.WorkStatisticsStart + 1)]);
            var requestType = typeof(AhelpSystem).GetNestedType("RelayRequest", flags)!;
            var request = JsonSerializer.Deserialize("{\"action\":\"work-statistics\",\"start\":" + AhelpStore.WorkStatisticsStart + ",\"end\":" + (AhelpStore.WorkStatisticsStart + 86400) + "}",
                requestType, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            response = (Task<object>)typeof(AhelpSystem).GetMethod("Relay", flags)!.Invoke(system, new[] { request })!;
        });
        await PoolManager.WaitUntil(Server, () => response.IsCompleted);
        var result = JsonSerializer.SerializeToElement(await response, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.That(result.GetProperty("version").GetInt32(), Is.EqualTo(1));
        Assert.That(result.GetProperty("counts").GetArrayLength(), Is.Zero);
        Assert.That(result.GetProperty("unlinked").GetInt64(), Is.EqualTo(1));
        Assert.That(result.GetProperty("trackingSince").GetInt64(), Is.GreaterThanOrEqualTo(AhelpStore.WorkStatisticsStart));
        Assert.That(result.ToString(), Does.Not.Contain("authorName").And.Not.Contain("text"));
    }
}
