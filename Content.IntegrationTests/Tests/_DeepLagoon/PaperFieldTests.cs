using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client.Paper.UI;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Paper;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using static Content.Shared.Paper.PaperComponent;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class PaperFieldTests
{
    [Test]
    public async Task FillSignedSheetFromReadingWindow()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        const string template = "[bold]ФИО[/bold] [field]\nДолжность [field]";
        const string partial = "[bold]ФИО[/bold] [field]\nДолжность Врач";
        const string complete = "[bold]ФИО[/bold] Иван\nДолжность Врач";
        var server = pair.Server.EntMan;
        EntityUid actor = default, sheet = default, pen = default;
        NetEntity net = default;
        var initial = 0;
        await pair.Server.WaitAssertion(() =>
        {
            actor = server.SpawnEntity("MobHuman", map.GridCoords);
            server.EnsureComponent<GodmodeComponent>(actor);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), actor);
            sheet = server.SpawnEntity("Paper", map.GridCoords);
            net = server.GetNetEntity(sheet);
            pen = server.SpawnEntity("Pen", map.GridCoords);
            var hands = server.System<SharedHandsSystem>();
            Assert.That(hands.TryPickupAnyHand(actor, sheet, animate: false), Is.True);
            Assert.That(hands.TryPickupAnyHand(actor, pen, animate: false), Is.True);
            Assert.That(hands.TryGetActiveItem(actor, out var item) && item == sheet, Is.True);
            var paper = server.GetComponent<PaperComponent>(sheet);
            var papers = server.System<PaperSystem>();
            papers.SetContent((sheet, paper), template);
            papers.TryStamp((sheet, paper), new StampDisplayInfo
            {
                StampedName = "stamp-component-stamped-name-default",
            }, "paper_stamp-generic");
            papers.TryStamp((sheet, paper), new StampDisplayInfo
            {
                StampedName = "Свидетель",
                Type = StampType.Signature,
            }, "paper_stamp-nf-signature");
            initial = paper.Revision;
            server.System<SharedUserInterfaceSystem>().OpenUi(sheet, PaperUiKey.Key, actor);
        });

        await pair.RunTicksSync(30);
        PaperWindow window = null;
        RichTextLabel label = null;
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client.EntMan;
            var ui = client.System<SharedUserInterfaceSystem>();
            Assert.That(ui.TryGetOpenUi(client.GetEntity(net), PaperUiKey.Key, out PaperBoundUserInterface bui), Is.True);
            window = (PaperWindow) typeof(PaperBoundUserInterface)
                .GetField("_window", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(bui);
            label = window.FindControl<RichTextLabel>("WrittenTextLabel");
            Assert.That(label.Visible, Is.True);
            var fields = label.Controls.ToArray();
            Assert.That(fields, Has.Length.EqualTo(2));
            Press(fields[0], EngineKeyFunctions.UIClick);
            var editor = fields[0].Children.OfType<LineEdit>().Single();
            editor.InsertAtCursor("Отмена");
            Press(editor, EngineKeyFunctions.TextReleaseFocus);
            Assert.That(fields[0].Children, Is.Empty);

            Press(fields[1], EngineKeyFunctions.UIClick);
            editor = fields[1].Children.OfType<LineEdit>().Single();
            editor.InsertAtCursor("Врач");
            window.Populate(client.GetComponent<PaperComponent>(client.GetEntity(net)));
            Assert.That(label.Controls.Last(), Is.SameAs(fields[1]));
            Assert.That(editor.HasKeyboardFocus(), Is.True);
            Press(editor, EngineKeyFunctions.TextSubmit);
        });
        await pair.RunTicksSync(20);
        await pair.Server.WaitAssertion(() =>
        {
            var paper = server.GetComponent<PaperComponent>(sheet);
            Assert.That(paper.Content, Is.EqualTo(partial));
            Assert.That(paper.Mode, Is.EqualTo(PaperAction.Read));
            Assert.That(paper.Writer, Is.Null);
            var first = partial.IndexOf(PaperFields.Marker, StringComparison.Ordinal);
            void Reject(int revision)
            {
                server.EventBus.RaiseLocalEvent(sheet, new PaperFillFieldMessage(revision, first, "Неверная запись")
                {
                    Actor = actor, UiKey = PaperUiKey.Key,
                });
                Assert.That(paper.Content, Is.EqualTo(partial));
            }

            Reject(initial);
            paper.EditingDisabled = true;
            Reject(paper.Revision);
            paper.EditingDisabled = false;
            paper.Writer = actor;
            paper.Mode = PaperAction.Write;
            Reject(paper.Revision);
            paper.Writer = null;
            paper.Mode = PaperAction.Read;
            var capacity = paper.ContentSize;
            paper.ContentSize = partial.Length;
            Reject(paper.Revision);
            paper.ContentSize = capacity;
            server.EnsureComponent<BlockWritingComponent>(actor);
            Reject(paper.Revision);
            server.RemoveComponent<BlockWritingComponent>(actor);
            var hands = server.System<SharedHandsSystem>();
            Assert.That(hands.TryDrop(actor, pen), Is.True);
            Reject(paper.Revision);
            Assert.That(hands.TryPickupAnyHand(actor, pen, animate: false), Is.True);
        });
        await pair.Client.WaitAssertion(() =>
        {
            var field = label.Controls.Single();
            Press(field, EngineKeyFunctions.UIClick);
            var editor = field.Children.OfType<LineEdit>().Single();
            editor.InsertAtCursor("Иван");
            var confirm = field.Children.OfType<BaseButton>().Single();
            Assert.That(confirm.Disabled, Is.False);
            confirm.Mode = BaseButton.ActionMode.Press;
            Press(confirm, EngineKeyFunctions.UIClick);
        });
        await pair.RunTicksSync(20);
        await pair.Server.WaitAssertion(() =>
        {
            var paper = server.GetComponent<PaperComponent>(sheet);
            Assert.That(paper.Content, Is.EqualTo(complete));
            Assert.That(paper.StampedBy, Has.Count.EqualTo(2));
        });
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(label.Controls, Is.Empty);
            Assert.That(pair.Client.EntMan.GetComponent<PaperComponent>(pair.Client.EntMan.GetEntity(net)).Content,
                Is.EqualTo(complete));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(StampType.Signature)]
    [TestCase(StampType.RubberStamp)]
    public async Task CheckboxesPreserveDraftsAndRespectCertification(StampType certification)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        const string template = "[checkbox] Получено\nФИО: [field]\n[checkbox] Проверено";
        const string first = "[checked] Получено\nФИО: [field]\n[checkbox] Проверено";
        const string both = "[checked] Получено\nФИО: [field]\n[checked] Проверено";
        var server = pair.Server.EntMan;
        EntityUid actor = default, sheet = default;
        PaperComponent paper = null;
        NetEntity net = default;
        var initial = 0;
        void SetMark(int revision, bool check)
        {
            server.EventBus.RaiseLocalEvent(sheet,
                new PaperSetCheckboxMessage(revision, 0, check) { Actor = actor, UiKey = PaperUiKey.Key });
        }

        await pair.Server.WaitAssertion(() =>
        {
            actor = server.SpawnEntity("MobHuman", map.GridCoords);
            server.EnsureComponent<GodmodeComponent>(actor);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), actor);
            sheet = server.SpawnEntity("Paper", map.GridCoords);
            net = server.GetNetEntity(sheet);
            paper = server.GetComponent<PaperComponent>(sheet);
            server.System<PaperSystem>().SetContent((sheet, paper), template);
            var hands = server.System<SharedHandsSystem>();
            Assert.That(hands.TryPickupAnyHand(actor, sheet, animate: false), Is.True);
            server.System<SharedUserInterfaceSystem>().OpenUi(sheet, PaperUiKey.Key, actor);
            initial = paper.Revision;
            SetMark(initial, true);
            Assert.That(paper.Content, Is.EqualTo(template), "A pen is required.");
            var pen = server.SpawnEntity("Pen", map.GridCoords);
            Assert.That(hands.TryPickupAnyHand(actor, pen, animate: false), Is.True);
            paper.EditingDisabled = true;
            SetMark(initial, true);
            Assert.That(paper.Content, Is.EqualTo(template), "A locked sheet cannot be marked.");
            paper.EditingDisabled = false;
        });

        await pair.RunTicksSync(30);
        RichTextLabel label = null;
        BaseButton Box(int index) => label.Controls.OfType<BaseButton>().ElementAt(index);
        LineEdit Editor() => label.Controls.SelectMany(c => c.Children).OfType<LineEdit>().Single();
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client.EntMan;
            Assert.That(client.System<SharedUserInterfaceSystem>().TryGetOpenUi(
                client.GetEntity(net), PaperUiKey.Key, out PaperBoundUserInterface bui), Is.True);
            var window = (PaperWindow) typeof(PaperBoundUserInterface)
                .GetField("_window", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(bui);
            label = window.FindControl<RichTextLabel>("WrittenTextLabel");
            Assert.That(label.Controls.OfType<BaseButton>().Count(), Is.EqualTo(2));
            Press(label.Controls.Single(c => c is not BaseButton), EngineKeyFunctions.UIClick);
            Editor().InsertAtCursor("Иван");
            Editor().CursorPosition = 2;
            Press(Box(0), EngineKeyFunctions.UIClick);
        });
        await pair.RunTicksSync(15);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(paper.Content, Is.EqualTo(first));
            SetMark(initial, false);
            Assert.That(paper.Content, Is.EqualTo(first), "A stale click must not undo the mark.");
        });
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(Editor().Text, Is.EqualTo("Иван"));
            Assert.That(Editor().CursorPosition, Is.EqualTo(2));
            Press(Box(0), EngineKeyFunctions.UIClick);
        });
        await pair.RunTicksSync(15);
        await pair.Server.WaitAssertion(() => Assert.That(paper.Content, Is.EqualTo(template)));
        await pair.Client.WaitAssertion(() => Press(Box(0), EngineKeyFunctions.UIClick));
        await pair.RunTicksSync(15);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(paper.Content, Is.EqualTo(first));
            var revision = paper.Revision;
            server.System<PaperSystem>().TryStamp((sheet, paper), new StampDisplayInfo
            {
                StampedName = certification == StampType.Signature ? "Свидетель" : "stamp-component-stamped-name-default",
                Type = certification,
            }, certification == StampType.Signature ? "paper_stamp-nf-signature" : "paper_stamp-generic");
            Assert.That(paper.Revision, Is.EqualTo(revision));
            SetMark(revision, false);
            Assert.That(paper.Content, Is.EqualTo(first), "The stamp arrived before the next client update.");
        });
        await pair.RunTicksSync(15);
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(Box(0).Disabled, Is.True);
            Assert.That(Box(1).Disabled, Is.False);
            Press(Box(1), EngineKeyFunctions.UIClick);
        });
        await pair.RunTicksSync(15);
        await pair.Server.WaitAssertion(() => Assert.That(paper.Content, Is.EqualTo(both)));
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(Box(1).Disabled, Is.True);
            Assert.That(Editor().Text, Is.EqualTo("Иван"));
            Editor().ForceSubmitText();
        });
        await pair.RunTicksSync(15);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(paper.Content, Is.EqualTo(both.Replace("[field]", "Иван")));
            Assert.That(paper.StampedBy.Single().Type, Is.EqualTo(certification));
        });
        await pair.CleanReturnAsync();
    }

    private static void Press(Control control, BoundKeyFunction key)
    {
        var args = new GUIBoundKeyEventArgs(key, BoundKeyState.Down, default, true, Vector2.Zero, Vector2.Zero);
        control.GetType().GetMethod("KeyBindDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(control, new object[] { args });
    }
}
