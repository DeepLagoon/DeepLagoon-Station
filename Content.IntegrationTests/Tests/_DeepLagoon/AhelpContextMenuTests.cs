using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Content.Client._DeepLagoon.Ahelp;
using Content.Client.Administration.Systems;
using Content.Client.Administration.UI;
using Content.Shared._DeepLagoon.Ahelp;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class AhelpContextMenuTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task MenuUsesTheMessageAuthorKeepsTheConversationAndRejectsStaleRequests(bool admin)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var actor = pair.Player!.UserId.UserId;
            var reporter = Guid.NewGuid();
            var otherAuthor = Guid.NewGuid();
            using var window = new AhelpWindow(pair.Client.EntMan.System<BwoinkSystem>(), actor, admin);
            var type = typeof(AhelpWindow);
            object Field(string name) => type.GetField(name, flags)!.GetValue(window)!;
            void Set(string name, object value) => type.GetField(name, flags)!.SetValue(window, value);
            void Call(string name, params object[] args) => type.GetMethod(name, flags)!.Invoke(window, args);
            Set("_target", reporter);
            Set("_round", "context-test");
            var lines = (SortedDictionary<long, AhelpLine>)Field("_lines");
            lines[1] = new AhelpLine(1, actor, "Administrator", "Visible message text", false, 1);
            lines[2] = new AhelpLine(2, otherAuthor, "Other author", "Another message", false, 2);
            var conversation = (string)type.GetProperty("ConversationKey", flags)!.GetValue(window)!;
            Call("OnWebAction", "context-menu", JsonSerializer.Serialize(new { id = 1, round = "context-test", conversation = "stale" }));
            Assert.That(Field("_messageContext"), Is.Null);
            Call("OnWebAction", "context-menu", JsonSerializer.Serialize(new { id = 1, round = "context-test", conversation }));
            var popup = (Popup)Field("_messageContext");
            Assert.That(popup, Is.Not.Null);
            Assert.That((Guid)Field("_contextPlayer"), Is.EqualTo(actor));
            Assert.That((Guid)Field("_target"), Is.EqualTo(reporter), "Opening an author's menu must not retarget the ticket");
            var buttons = Descendants(popup).OfType<Button>().ToArray();
            Assert.That(buttons.Any(button => button.Text == "Копировать текст" && !button.Disabled), Is.True);
            if (!admin)
                Assert.That(buttons, Has.Length.EqualTo(1), "Player windows expose copying only, even when the test client has host permissions");
            else
            {
                Assert.That(buttons.Select(button => button.Text), Does.Contain("VV игрока").And.Contain("К телу").And.Contain("Бан"));
                var kick = buttons.Single(button => button.Text == "Кик");
                Assert.That(kick.Disabled, Is.False);
                var pressed = (Action<BaseButton.ButtonEventArgs>)typeof(BaseButton).GetField("OnPressed", flags)!.GetValue(kick)!;
                pressed(new BaseButton.ButtonEventArgs(kick, null!));
                var confirmations = (Dictionary<Button, ConfirmationData>)Field("_contextConfirmations");
                Assert.That(confirmations.ContainsKey(kick), Is.True, "The first click must request confirmation rather than kick the player");
                var cancellation = confirmations[kick].Cancellation;
                Call("OpenMessageContext", 2L);
                Assert.That(confirmations.ContainsKey(kick), Is.False, "Changing authors must discard the previous confirmation");
                Assert.That(cancellation.IsCancellationRequested, Is.True, "Closing a menu must cancel timers that reference its controls");
                Assert.That((Guid)Field("_contextPlayer"), Is.EqualTo(otherAuthor));
                Assert.That((Guid)Field("_target"), Is.EqualTo(reporter));
                var otherMenu = (Popup)Field("_messageContext");
                var vv = Descendants(otherMenu).OfType<Button>().Single(button => button.Text == "VV игрока");
                var inspect = (Action<BaseButton.ButtonEventArgs>)typeof(BaseButton).GetField("OnPressed", flags)!.GetValue(vv)!;
                inspect(new BaseButton.ButtonEventArgs(vv, null!));
            }
            Call("CloseMessageContext");
        });
        // Let modal removal finish and exercise deferred disposal and queued server replies.
        await pair.RunTicksSync(3);
        await pair.CleanReturnAsync();
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (var child in parent.Children)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
