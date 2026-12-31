using System;
using System.Linq;
using System.Numerics;
using Content.Client.UserInterface.Systems.Chat;
using Content.Server.Chat.Systems;
using Content.Server.Database;
using Content.Server._DeepLagoon.Currency;
using Content.Shared._DeepLagoon.Speech;
using Content.Shared.Mind;
using Content.Shared.Preferences;
using Content.Server.Radio.EntitySystems;
using Content.Server.VoiceMask;
using Content.Shared._EinsteinEngines.Language;
using Content.Shared.Chat;
using Content.Shared.Inventory;
using Content.Shared.IdentityManagement;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class VoiceMaskChatTests
{
    [Test]
    public async Task ListenerReceivesMaskedSpeechInLocalAndRadioChat()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var sender = await server.AddDummySession();
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var chat = server.System<ChatSystem>();
        var radio = server.System<RadioSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var channel = new ProtoId<RadioChannelPrototype>("CentCom");
        EntityUid speaker = default;
        EntityUid mask = default;
        string realName = null;

        await server.WaitAssertion(() =>
        {
            speaker = entities.SpawnEntity("MobVulpkanin", map.GridCoords);
            realName = entities.GetComponent<MetaDataComponent>(speaker).EntityName;
            var minds = server.System<SharedMindSystem>();
            var mind = minds.CreateMind(sender.UserId, realName);
            minds.TransferTo(mind, speaker);
            var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human").WithName(realName)
                .WithSpeechBarks(new SpeechBarkSettings { ChatNameColor = "#FFC041" });
            chat.CaptureChatName(mind, sender.UserId, profile);
            server.System<LagoonEconomySystem>().Remember(sender,
                new LagoonEconomySnapshot(0, new LagoonEconomyState
                {
                    Revision = long.MaxValue, PassTier = 3, PassTicks = TimeSpan.FromHours(1).Ticks,
                }));
            var listener = entities.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.7f, 0)));
            entities.AddComponent<ActiveRadioComponent>(listener).Channels.Add(channel);
            entities.AddComponent<IntrinsicRadioReceiverComponent>(listener);
            server.PlayerMan.SetAttachedEntity(pair.Player!, listener);
            mask = entities.SpawnEntity("ClothingMaskGasVoiceChameleon", map.GridCoords);
            Assert.That(inventory.TryEquip(speaker, mask, "mask"), Is.True);
            var voice = entities.GetComponent<VoiceMaskComponent>(mask);
            voice.VoiceMaskName = "Alias";
            voice.VoiceMaskSpeechVerb = "DefaultMumble";
        });
        await pair.RunTicksSync(5);

        await Check("TauCetiBasic", "Test.", "chat-speech-verb-mumble");
        await Check("Canilunzt", "Test.", "chat-speech-verb-mumble", obfuscated: true);
        await server.WaitAssertion(() => Assert.That(inventory.TryUnequip(speaker, "mask"), Is.True));
        // Unequipping queues the apparent identity change for the next update.
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(Identity.Name(speaker, entities), Is.EqualTo(realName));
            Assert.That(server.System<LagoonEconomySystem>().PurchasedTier(sender), Is.EqualTo(3));
            Assert.That(sender.AttachedEntity, Is.EqualTo(speaker));
            Assert.That(chat.ColorSpeaker(speaker, realName), Does.Contain("[ChatName=#FFC041]"));
        });
        await Check("TauCetiBasic", "Test?", "chat-speech-verb-question", masked: false);
        await Check("Canilunzt", "Test?", "chat-speech-verb-question", obfuscated: true, masked: false);
        await pair.CleanReturnAsync();

        async Task Check(string languageId, string text, string verb, bool obfuscated = false, bool masked = true)
        {
            var start = 0;
            await client.WaitPost(() => start = client.ResolveDependency<IUserInterfaceManager>()
                .GetUIController<ChatUIController>().History.Count);
            await server.WaitPost(() =>
            {
                var language = prototypes.Index<LanguagePrototype>(languageId);
                chat.TrySendInGameICMessage(speaker, text, InGameICChatType.Speak, ChatTransmitRange.Normal,
                    languageOverride: language);
                radio.SendRadioMessage(speaker, text, channel, speaker, language: language);
            });
            await pair.RunTicksSync(5);
            await client.WaitAssertion(() =>
            {
                var history = client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>().History;
                foreach (var type in new[] { ChatChannel.Local, ChatChannel.Radio })
                {
                    var msg = history.Skip(start).Single(entry => entry.Msg.Channel == type).Msg;
                    Assert.That(msg.HideChat, Is.False);
                    Assert.That(msg.WrappedMessage, Does.Contain(Loc.GetString(verb)));
                    Assert.That(msg.WrappedMessage, Does.Contain(masked ? "Alias" : realName));
                    Assert.That(msg.WrappedMessage, Does.Not.Contain(masked ? realName : "Alias"));
                    Assert.That(msg.WrappedMessage.Contains("[ChatName=#FFC041]"), Is.EqualTo(!masked), type.ToString());
                    Assert.That(msg.Message == text, Is.EqualTo(!obfuscated));
                }
            });
        }
    }
}
