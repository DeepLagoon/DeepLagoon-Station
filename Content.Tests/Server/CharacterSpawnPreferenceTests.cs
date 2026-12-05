using System;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared.Preferences;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using NUnit.Framework;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Network;

namespace Content.Tests.Server;

[TestFixture]
public sealed class CharacterSpawnPreferenceTests
{
    [Test]
    public async Task StationDefaultAndApartmentChoicePersistSeparatelyForEachCharacter()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connection).Options;
        var user = new NetUserId(Guid.NewGuid());
        await using (var db = new SqliteServerDbContext(options))
        {
            await db.Database.MigrateAsync();
            db.Preference.Add(new Preference { UserId = user.UserId, AdminOOCColor = "#000000" });
            await db.SaveChangesAsync();
        }
        var database = new ServerDbSqlite(() => options, true, Mock.Of<IConfigurationManager>(), true, Mock.Of<ISawmill>());
        var station = new HumanoidCharacterProfile();
        var apartment = station.WithSpawnPriorityPreference(SpawnPriorityPreference.Apartment);
        Assert.That(station.SpawnPriority, Is.EqualTo(SpawnPriorityPreference.None));
        Assert.That(apartment.WithName("Renamed character").Clone().SpawnPriority, Is.EqualTo(SpawnPriorityPreference.Apartment));
        await database.SaveCharacterSlotAsync(user, station, 0);
        await database.SaveCharacterSlotAsync(user, apartment, 1);
        var loaded = (await database.GetPlayerPreferencesAsync(user))!;
        Assert.That(((HumanoidCharacterProfile)loaded.Characters[0]).SpawnPriority, Is.EqualTo(SpawnPriorityPreference.None));
        Assert.That(((HumanoidCharacterProfile)loaded.Characters[1]).SpawnPriority, Is.EqualTo(SpawnPriorityPreference.Apartment));
    }
}
