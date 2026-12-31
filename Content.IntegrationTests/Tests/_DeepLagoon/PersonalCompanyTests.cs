using System.Linq;
using System.Net;
using System.Text.Json;
using Content.Client.Lobby;
using Content.Client.Lobby.UI;
using Content.Client.Players.PlayTimeTracking;
using Content.Server.Database;
using Content.Server.Examine;
using Content.Server.Preferences.Managers;
using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Company;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Inventory;
using Content.Shared.PDA;
using Content.Shared.Preferences;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Maths;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using ClientCompanies = Content.Client._Mono.Company.CompanyManager;
using ServerCompanies = Content.Server._Mono.Company.CompanyManager;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class PersonalCompanyTests
{
    private static readonly ProtoId<CompanyPrototype> Limenor = "Limenor";

    [Test]
    public async Task BindingNeedsOneExactMatchAndSurvivesNameReuse()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var db = pair.Server.ResolveDependency<IServerDbManager>();
        var first = new NetUserId(Guid.NewGuid());
        var second = new NetUserId(Guid.NewGuid());
        const string name = "TestCompanyMember";
        Assert.That(await db.BindPersonalCompany("Limenor", name), Is.Null);
        await db.UpdatePlayerRecordAsync(first, name, IPAddress.Loopback, null);
        await db.UpdatePlayerRecordAsync(second, name, IPAddress.Loopback, null);
        Assert.That(await db.BindPersonalCompany("Limenor", name), Is.Null);
        Assert.That(await db.GetCompanyMembers("Limenor"), Is.Empty);

        await db.UpdatePlayerRecordAsync(second, name + "2", IPAddress.Loopback, null);
        var member = await db.BindPersonalCompany("Limenor", name);
        Assert.That(member?.PlayerUserId, Is.EqualTo(first.UserId));
        Assert.That(member?.Owner, Is.False);
        await db.UpdatePlayerRecordAsync(first, "Renamed", IPAddress.Loopback, null);
        await db.UpdatePlayerRecordAsync(second, name, IPAddress.Loopback, null);
        Assert.That((await db.BindPersonalCompany("Limenor", name))?.PlayerUserId, Is.EqualTo(first.UserId));
        Assert.That((await db.GetCompanyMembers("Limenor")).Count(), Is.EqualTo(1));

        // Ambiguous pre-existing data must not unlock the company for both accounts.
        await db.AddCompanyMember(second.UserId, "Limenor");
        Assert.That(await db.BindPersonalCompany("Limenor", name), Is.Null);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ExamineWornIdShowsCompanyForNamedAndBlankCardsInPda()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var pda = entities.SpawnAttachedTo("PassengerPDA", map.GridCoords);
            Assert.That(entities.System<InventorySystem>().TryEquip(body, pda, "id", force: true), Is.True);
            var card = entities.GetComponent<PdaComponent>(pda).ContainedId!.Value;
            var ids = entities.System<SharedIdCardSystem>();
            var examine = entities.System<IdExaminableSystem>();
            foreach (var name in new[] { "", "Test Character" })
            {
                ids.TryChangeFullName(card, name);
                ids.TryChangeCompanyName(card, "None");
                var label = examine.GetMessage(body);
                Assert.That(label, Does.Not.Contain("[color=").And.Not.Contain("None"));
                foreach (var companyId in new[] { "TheHive", "AetherionDynamics" })
                {
                    var company = pair.Server.ProtoMan.Index<CompanyPrototype>(companyId);
                    ids.TryChangeCompanyName(card, companyId);
                    Assert.That(examine.GetMessage(body),
                        Is.EqualTo($"{label} - [color={company.Color.ToHex()}]{company.Name}[/color]"));
                }
            }
            entities.DeleteEntity(body);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OnlyBoundAccountCanSelectSaveAndSpawnWithCompany()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var server = pair.Server;
        var client = pair.Client;
        var player = pair.Player!;
        var manager = server.ResolveDependency<ServerCompanies>();
        var map = await pair.CreateTestMap();
        await server.WaitPost(() => server.CfgMan.SetCVar(MonoCVars.CompanyWhitelist, false));
        await pair.RunTicksSync(10);

        void CheckEditor(bool allowed)
        {
            var companies = client.ResolveDependency<ClientCompanies>();
            var prototypes = client.ResolveDependency<IPrototypeManager>();
            var company = prototypes.Index(Limenor);
            Assert.That(company.Name, Is.EqualTo("Лименор"));
            Assert.That(company.Color, Is.EqualTo(Color.FromHex("#800080")));
            Assert.That(company.Description, Is.Empty);
            Assert.That(companies.IsAllowed("TheViperGroup"), Is.EqualTo(!client.CfgMan.GetCVar(MonoCVars.CompanyWhitelist)));
            using var editor = new HumanoidProfileEditor(client.ResolveDependency<IClientPreferencesManager>(),
                client.ResolveDependency<IConfigurationManager>(), client.EntMan, client.ResolveDependency<IFileDialogManager>(),
                client.ResolveDependency<ILogManager>(), client.ResolveDependency<IPlayerManager>(), prototypes,
                client.ResolveDependency<IResourceCache>(), client.ResolveDependency<JobRequirementsManager>(),
                client.ResolveDependency<MarkingManager>(), companies);
            editor.SetProfile(HumanoidCharacterProfile.DefaultWithSpecies("Human"), 0);
            using var data = JsonDocument.Parse(editor.CreateTguiProfileState("company").ToString());
            var ids = data.RootElement.GetProperty("companyOptions").EnumerateArray()
                .Select(o => o.GetProperty("id").GetString()).ToArray();
            Assert.That(ids, Does.Contain("TheHive").And.Contain("AetherionDynamics"));
            Assert.That(ids.Contains("Limenor"), Is.EqualTo(allowed));
            Assert.That(editor.HandleTguiProfileAction("company", "{\"value\":\"Limenor\"}"), Is.EqualTo(allowed));
            var imported = editor.Profile!.WithCompany("Limenor");
            imported.EnsureValid(client.PlayerMan.LocalSession!, IoCManager.Instance!);
            Assert.That(imported.Company, Is.EqualTo(allowed ? "Limenor" : "None"));
        }

        void CheckServer(bool allowed)
        {
            var expected = allowed ? "Limenor" : "None";
            Assert.That(manager.IsAllowed(player, "Limenor"), Is.EqualTo(allowed));
            var prefs = server.ResolveDependency<IServerPreferencesManager>();
            var slot = prefs.GetPreferences(player.UserId).SelectedCharacterIndex;
            var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human").WithCompany("Limenor");
            prefs.SetProfile(player.UserId, slot, profile, authoritative: false, persist: false).GetAwaiter().GetResult();
            Assert.That(((HumanoidCharacterProfile) prefs.GetPreferences(player.UserId).SelectedCharacter).Company, Is.EqualTo(expected));

            var entities = server.EntMan;
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var card = entities.SpawnAttachedTo("PassengerIDCard", map.GridCoords);
            var inventory = entities.System<InventorySystem>();
            Assert.That(inventory.TryEquip(body, card, "id", force: true), Is.True);
            void Spawn(string job, string result)
            {
                entities.EventBus.RaiseEvent(EventSource.Local, new PlayerSpawnCompleteEvent(body, player, job,
                    true, true, 1, map.MapUid, profile.WithCompany("Limenor")));
                Assert.That(entities.GetComponent<CompanyComponent>(body).CompanyName.Id, Is.EqualTo(result));
                Assert.That(entities.GetComponent<IdCardComponent>(card).CompanyName.Id, Is.EqualTo(result));
            }

            Spawn("Pirate", "PDV");
            Spawn("Contractor", expected);
            var wornId = entities.System<IdExaminableSystem>().GetMessage(body);
            Assert.That(wornId.Contains("Лименор"), Is.EqualTo(allowed));
            if (allowed)
                Assert.That(wornId, Does.EndWith($"[color={Color.FromHex("#800080").ToHex()}]Лименор[/color]"));
            // A card inside another player's inventory is hidden from direct examination.
            Assert.That(inventory.TryUnequip(body, "id", out _, force: true), Is.True);
            var observer = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var system = entities.System<ExamineSystem>();
            Assert.That(system.IsInDetailsRange(observer, card), Is.True);
            var examine = system.GetExamineText(card, observer);
            Assert.That(examine.ToString().Contains("Лименор"), Is.EqualTo(allowed));
            if (allowed)
                Assert.That(examine.ToMarkup(), Does.Contain(FormattedMessage.FromMarkupOrThrow("[color=#800080]Лименор[/color]").ToMarkup()));
            entities.DeleteEntity(card);
            entities.DeleteEntity(body);
            entities.DeleteEntity(observer);
        }

        await client.WaitAssertion(() =>
        {
            Assert.That(client.CfgMan.GetCVar(MonoCVars.CompanyWhitelist), Is.False);
            CheckEditor(false);
        });
        await server.WaitAssertion(() => CheckServer(false));
        var db = server.ResolveDependency<IServerDbManager>();
        await db.UpdatePlayerRecordAsync(player.UserId, "Malamo", IPAddress.Loopback, null);
        await server.WaitAssertion(() =>
        {
            manager.LoadCompaniesData().GetAwaiter().GetResult();
            Assert.That(manager.SetOwner("Limenor", player.UserId, true), Is.False);
            manager.RemoveMember(player.UserId, "Limenor").GetAwaiter().GetResult();
            manager.SendCompanyWhitelist(player.Channel);
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() => CheckEditor(true));
        await server.WaitAssertion(() => CheckServer(true));
        await server.WaitPost(() => server.CfgMan.SetCVar(MonoCVars.CompanyWhitelist, true));
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            Assert.That(client.CfgMan.GetCVar(MonoCVars.CompanyWhitelist), Is.True);
            CheckEditor(true);
        });
        await pair.CleanReturnAsync();
    }
}
