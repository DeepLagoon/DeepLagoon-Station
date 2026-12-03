using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.Database;

public partial interface IServerDbManager
{
    Task<CryptoConversionResult> ConvertGoidaAsync(Guid user, CryptoConversionRequest request, long now, CancellationToken cancel = default);
}

public sealed partial class ServerDbManager
{
    public Task<CryptoConversionResult> ConvertGoidaAsync(Guid user, CryptoConversionRequest request, long now, CancellationToken cancel = default)
        => RunDbCommand(() => _db.ConvertGoidaAsync(user, request, now, cancel));
}

public abstract partial class ServerDbBase
{
    public async Task<CryptoConversionResult> ConvertGoidaAsync(Guid user, CryptoConversionRequest request, long now, CancellationToken cancel = default)
    {
        await using var db = await GetDb(cancel);
        return await ExchangeOperations.ConvertGoida(db.DbContext, user, request, now, cancel);
    }
}
