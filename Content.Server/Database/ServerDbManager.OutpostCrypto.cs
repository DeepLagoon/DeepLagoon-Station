using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.Database;

public partial interface IServerDbManager
{
    Task<OutpostCryptoPurchase[]> SampleOutpostCryptoAsync(Guid epoch, long now, int active, long hourly, int round, CancellationToken cancel = default);
}
public sealed partial class ServerDbManager
{
    public Task<OutpostCryptoPurchase[]> SampleOutpostCryptoAsync(Guid epoch, long now, int active, long hourly, int round, CancellationToken cancel = default)
        => RunDbCommand(() => _db.SampleOutpostCryptoAsync(epoch, now, active, hourly, round, cancel));
}
public abstract partial class ServerDbBase
{
    public async Task<OutpostCryptoPurchase[]> SampleOutpostCryptoAsync(Guid epoch, long now, int active, long hourly, int round, CancellationToken cancel = default)
    {
        await using var db = await GetDb(cancel);
        return await ExchangeOperations.SampleOutposts(db.DbContext, epoch, now, active, hourly, round, cancel);
    }
}
