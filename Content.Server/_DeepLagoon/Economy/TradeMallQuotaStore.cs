using Microsoft.Data.Sqlite;

namespace Content.Server._DeepLagoon.Economy;

internal sealed class TradeMallQuotaStore : IDisposable
{
    internal const int DailyLimit = 250;

    private readonly SqliteConnection _connection;

    public TradeMallQuotaStore(string path)
    {
#if USE_SYSTEM_SQLITE
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
#endif
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString());

        try
        {
            _connection.Open();
            using var command = _connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                CREATE TABLE IF NOT EXISTS trade_mall_quota (
                    player TEXT PRIMARY KEY NOT NULL,
                    day INTEGER NOT NULL,
                    purchases INTEGER NOT NULL,
                    sales INTEGER NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public static int MoscowDay(DateTimeOffset now) =>
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(3)).DateTime).DayNumber;

    // A clock rollback must not reopen an earlier day's quota. Only advance the stored day.
    public (int Purchases, int Sales, int Day) GetRemaining(Guid player, int day)
    {
        using var command = Command(player, day, """
            SELECT purchases, sales, day FROM trade_mall_quota
            WHERE player = $player AND day >= $day
            """);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return (DailyLimit, DailyLimit, day);

        return (Remaining(reader.GetInt64(0)), Remaining(reader.GetInt64(1)), reader.GetInt32(2));

        static int Remaining(long used) => (int)Math.Max(0L, DailyLimit - used);
    }

    public int? ReservePurchase(Guid player, int day)
    {
        using var command = Command(player, day, """
            INSERT INTO trade_mall_quota (player, day, purchases, sales)
            VALUES ($player, $day, 1, 0)
            ON CONFLICT(player) DO UPDATE SET
                day = MAX(day, $day),
                purchases = CASE WHEN day >= $day THEN purchases + 1 ELSE 1 END,
                sales = CASE WHEN day >= $day THEN sales ELSE 0 END
            WHERE day < $day OR purchases < $limit
            RETURNING day
            """);
        command.Parameters.AddWithValue("$limit", DailyLimit);
        return command.ExecuteScalar() is long reservedDay ? checked((int)reservedDay) : null;
    }

    public void CancelPurchase(Guid player, int day)
    {
        using var command = Command(player, day, """
            UPDATE trade_mall_quota SET purchases = purchases - 1
            WHERE player = $player AND day = $day AND purchases > 0
            """);
        command.ExecuteNonQuery();
    }

    public long? RecordSale(Guid player, int day, bool crafted)
    {
        using var command = Command(player, day, """
            INSERT INTO trade_mall_quota (player, day, purchases, sales)
            VALUES ($player, $day, 0, 1)
            ON CONFLICT(player) DO UPDATE SET
                day = MAX(day, $day),
                purchases = CASE WHEN day >= $day THEN purchases ELSE 0 END,
                sales = CASE WHEN day >= $day THEN sales + 1 ELSE 1 END
            WHERE day < $day OR sales < $limit OR $crafted
            RETURNING sales
            """);
        command.Parameters.AddWithValue("$limit", DailyLimit);
        command.Parameters.AddWithValue("$crafted", crafted);
        return (long?)command.ExecuteScalar();
    }

    private SqliteCommand Command(Guid player, int day, string sql)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$player", player);
        command.Parameters.AddWithValue("$day", day);
        return command;
    }

    public void Dispose() => _connection.Dispose();
}
