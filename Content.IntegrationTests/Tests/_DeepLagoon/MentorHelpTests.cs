using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Content.Client._DeepLagoon.Ahelp;
using Content.Client.Administration.Systems;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Server._DeepLagoon.Ahelp;
using Content.Server.Players.PlayTimeTracking;
using Content.Server.Preferences.Managers;
using Content.Shared.CCVar;
using Content.Shared.Database;
using Content.Shared._DeepLagoon.Ahelp;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class MentorHelpTests
{
    [Test]
    public async Task AdminCanContactPlayerFromF1WithoutAnOpenTicketOrPayment()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var server = pair.Server;
        var session = pair.Player!;
        var admins = server.ResolveDependency<IAdminManager>();
        var config = server.ResolveDependency<IConfigurationManager>();
        var database = server.ResolveDependency<IServerDbManager>();
        var player = new Robust.Shared.Network.NetUserId(Guid.NewGuid());
        await database.UpdatePlayerRecordAsync(player, "ContactTarget", System.Net.IPAddress.Loopback, null);
        var system = server.System<AhelpSystem>();
        var client = pair.Client.System<BwoinkSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var store = (AhelpStore)typeof(AhelpSystem).GetProperty("Store", flags)!.GetValue(system)!;
        var states = new List<AhelpSnapshot>();
        await pair.Client.WaitPost(() => client.TicketSnapshot += states.Add);
        await server.WaitPost(() =>
        {
            config.SetCVar(CCVars.ConsoleLoginLocal, false);
            admins.ReloadAdmin(session);
            typeof(AhelpSystem).GetField("_nextMaintenance", flags)!.SetValue(system, TimeSpan.MaxValue);
            config.SetCVar(CCVars.AhelpTickets, true);
        });
        await PoolManager.WaitUntil(server, () => !admins.IsAdmin(session, true));
        await database.AddAdminAsync(new Admin { UserId = session.UserId.UserId,
            Flags = new() { new AdminFlag { Flag = "ADMINHELP" } } });
        await server.WaitPost(() => admins.ReloadAdmin(session));
        await PoolManager.WaitUntil(server, () => admins.IsAdmin(session));
        store.SetForumModes(true, true);
        async Task<AhelpSnapshot> Send(AhelpRequest request)
        {
            await pair.Client.WaitPost(() => client.SendTicket(request));
            for (var n = 0; n < 150 && states.All(s => s.Operation != request.Operation); n++)
                await pair.RunTicksSync(3);
            return states.Single(s => s.Operation == request.Operation);
        }
        var empty = await Send(new AhelpRequest(AhelpAction.Read, default, player.UserId, Guid.NewGuid()));
        Assert.That(empty.Selected, Is.Null);
        var opened = await Send(new AhelpRequest(AhelpAction.Send, default, player.UserId, Guid.NewGuid(),
            "Hello", round: empty.Round));
        Assert.That(opened.Error, Is.Empty);
        var t = opened.Selected!;
        Assert.That(t.AdminStarted && t.Forum, Is.True);
        Assert.That(t.Player, Is.EqualTo(player.UserId));
        Assert.That(t.Assignee, Is.EqualTo(session.UserId.UserId));
        Assert.That(t.Status, Is.EqualTo(AhelpStatus.Claimed));
        Assert.That(opened.Lines.Single().Text, Is.EqualTo("Hello"));
        Assert.That(store.Read(player.UserId, false, default, default, 0).Lines.Single().Text, Is.EqualTo("Hello"));
        Assert.That(store.Reserve(t.Id), Is.True);
        var balance = await database.GetLagoonCoinsAsync(session.UserId);
        var result = await Send(new AhelpRequest(AhelpAction.Resolve, t.Id, player.UserId, Guid.NewGuid(),
            round: opened.Round, assignment: t.Assignment, recipient: session.UserId.UserId));
        Assert.That(result.Error, Is.Empty);
        Assert.That(store.Complete(t.Id, DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Applied, Is.True);
        Assert.That(store.Rewards(), Is.Empty);
        await server.WaitAssertion(() => typeof(AhelpSystem).GetMethod("Maintain", flags)!.Invoke(system, null));
        await PoolManager.WaitUntil(server, () => !(bool)typeof(AhelpSystem).GetField("_maintaining", flags)!.GetValue(system)!);
        Assert.That(await database.GetLagoonCoinsAsync(session.UserId), Is.EqualTo(balance));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ForumMentorFirstUploadTakesTicketOnlyWhenImageArrives()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var server = pair.Server;
        var session = pair.Player!;
        var uid = session.UserId.UserId;
        var admins = server.ResolveDependency<IAdminManager>();
        var config = server.ResolveDependency<IConfigurationManager>();
        var db = server.ResolveDependency<IServerDbManager>();
        var system = server.System<AhelpSystem>();
        var client = pair.Client.System<BwoinkSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var store = (AhelpStore)typeof(AhelpSystem).GetProperty("Store", flags)!.GetValue(system)!;
        var states = new List<AhelpSnapshot>();
        await pair.Client.WaitPost(() => client.TicketSnapshot += states.Add);
        await server.WaitPost(() =>
        {
            config.SetCVar(CCVars.ConsoleLoginLocal, false);
            admins.ReloadAdmin(session);
            typeof(AhelpSystem).GetField("_nextMaintenance", flags)!.SetValue(system, TimeSpan.MaxValue);
            config.SetCVar(CCVars.AhelpTickets, true);
        });
        await PoolManager.WaitUntil(server, () => !admins.IsAdmin(session, true));
        var rank = new AdminRank { Name = "Ментор", ShortName = "M", Flags = new() };
        await db.AddAdminRankAsync(rank);
        await db.AddAdminAsync(new Admin { UserId = uid, AdminRankId = rank.Id, Flags = new() });
        store.SetForumModes(true, true);
        var player = Guid.NewGuid();
        var id = store.Send(default, player, "Player", player, "Player", false, false,
            "question", "open", 1, mentor: true).Event!.Ticket.Id;
        async Task<AhelpSnapshot> Receive(Guid operation)
        {
            for (var n = 0; n < 150 && states.All(s => s.Operation != operation); n++)
                await pair.RunTicksSync(3);
            return states.Single(s => s.Operation == operation);
        }
        var read = Guid.NewGuid();
        await pair.Client.WaitPost(() => client.SendTicket(new AhelpRequest(AhelpAction.Read, id,
            operation: read, mentor: true)));
        var snapshot = await Receive(read);
        Assert.That(snapshot.Access, Is.EqualTo(MentorAccess.Mentor));
        Assert.That(snapshot.Selected!.Player, Is.EqualTo(Guid.Empty));
        async Task<AhelpSnapshot> Upload(byte[] data)
        {
            var op = Guid.NewGuid();
            await pair.Client.WaitPost(() => client.SendTicket(new AhelpRequest(AhelpAction.Send, id,
                operation: op, file: "reply.png", size: data.Length, round: snapshot.Round, mentor: true)));
            await pair.RunTicksSync(10);
            Assert.That(store.Get(id)!.Assignee, Is.Null);
            Assert.That(states.Any(s => s.Operation == op), Is.False);
            await pair.Client.WaitPost(() => client.SendTicketChunk(new AhelpUpload(op, 0, data)));
            return await Receive(op);
        }
        Assert.That((await Upload([1, 2, 3])).Error, Is.EqualTo("invalid_image"));
        Assert.That(store.Get(id)!.Assignee, Is.Null);
        var sent = await Upload(Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        Assert.That(sent.Error, Is.Empty);
        Assert.That(sent.Selected!.Assignee, Is.EqualTo(uid));
        Assert.That(sent.Selected.Answered, Is.True);
        Assert.That(store.Read(player, false, id, player, 0, mentor: true).Lines.Last().Mime, Is.EqualTo("image/png"));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HelpedOpensVisibleRecipientsAndSurvivesOnlySameAssignmentRefreshes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        await pair.Client.WaitAssertion(() =>
        {
            var actor = Guid.NewGuid();
            var helper = new MentorRecipient(Guid.NewGuid(), "Helper");
            var ticket = new AhelpTicket(Guid.NewGuid(), 7, actor, "Player", helper.Id, helper.Name,
                AhelpStatus.Claimed, 1, Mentor: true, Assignment: 3, Answered: true, Forum: true);
            using var window = new AhelpWindow(new BwoinkSystem(), actor, false, true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(AhelpWindow);
            object Field(string name) => type.GetField(name, flags)!.GetValue(window)!;
            var scroll = (ScrollContainer) Field("_mentorScroll");
            var rows = (BoxContainer) Field("_mentorRows");
            void Load(AhelpTicket current, params MentorRecipient[] recipients)
            {
                var read = Guid.NewGuid();
                type.GetField("_readId", flags)!.SetValue(window, read);
                type.GetMethod("OnState", flags)!.Invoke(window, [new AhelpSnapshot(true, [current], current,
                    [], 0, operation: read, round: "round", mentor: true, panel: new MentorPanel(recipients, []))]);
            }
            void Toggle()
            {
                var button = ((BoxContainer) Field("_toolbar")).Children.OfType<Button>().Single(b => b.Text == "Помогло");
                var press = (Action<BaseButton.ButtonEventArgs>)typeof(BaseButton).GetField("OnPressed", flags)!.GetValue(button)!;
                press(new BaseButton.ButtonEventArgs(button, null!));
            }
            void CheckLayout(int count)
            {
                var size = new Vector2(600, 450);
                var thread = (BoxContainer) Field("_thread");
                // This detached window has no UI frame to process the queued layout of replaced rows.
                foreach (var control in new Robust.Client.UserInterface.Control[] { rows, scroll, thread })
                {
                    control.InvalidateMeasure();
                    control.InvalidateArrange();
                }
                thread.Measure(size);
                thread.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
                Assert.That(scroll.Visible, Is.True);
                Assert.That(scroll.Height, Is.GreaterThan(0).And.LessThanOrEqualTo(145));
                var buttons = rows.Children.OfType<Button>().ToArray();
                Assert.That(buttons, Has.Length.EqualTo(count));
                Assert.That(buttons[0].Text, Is.EqualTo("Подтвердить помощь · Helper · 1 LC"));
                Assert.That(buttons[0].Height, Is.Positive,
                    $"Count {count}, panel {scroll.Size}/{scroll.DesiredSize}, rows {rows.Size}/{rows.DesiredSize}, button {buttons[0].Size}/{buttons[0].DesiredSize}");
                Assert.That(buttons[0].Disabled, Is.False);
                Assert.That(Field("_operation"), Is.EqualTo(Guid.Empty), "Opening the list must not approve a payment");
            }

            Load(ticket, helper);
            Assert.That(scroll.Visible, Is.False);
            Toggle();
            CheckLayout(1);
            Load(ticket, helper);
            CheckLayout(1);
            Load(ticket, new[] { helper }.Concat(Enumerable.Range(1, 10)
                .Select(i => new MentorRecipient(Guid.NewGuid(), $"Mentor{i}"))).ToArray());
            CheckLayout(11);
            Load(ticket with { Assignment = 4 }, helper);
            Assert.That(scroll.Visible, Is.False);
            Toggle();
            Load(ticket with { Assignment = 4 });
            Assert.That(scroll.Visible, Is.False);
            Load(ticket with { Assignment = 4 }, helper);
            Assert.That(scroll.Visible, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AdminTicketActionsStayBetweenSidePanelsAfterClaim()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        await pair.Client.WaitAssertion(() =>
        {
            var actor = Guid.NewGuid();
            var ticket = new AhelpTicket(Guid.NewGuid(), 7, Guid.NewGuid(), "Player", null, null,
                AhelpStatus.New, 1, Forum: true);
            using var window = new AhelpWindow(new BwoinkSystem(), actor, true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(AhelpWindow);
            Container Field(string name) => (Container) type.GetField(name, flags)!.GetValue(window)!;
            var body = Field("_body");
            var thread = Field("_thread");
            var toolbar = Field("_toolbar");
            var navigation = Field("_navigation");
            var filters = Field("_sidebar").Children.First();
            window.FocusPlayer(ticket.Player);

            void Load(AhelpTicket current)
            {
                var id = Guid.NewGuid();
                type.GetField("_readId", flags)!.SetValue(window, id);
                type.GetMethod("OnState", flags)!.Invoke(window, [new AhelpSnapshot(true, [current], current,
                    [], 0, operation: id, round: "round")]);
                // Give headless buttons realistic widths independent of the test font.
                foreach (var button in toolbar.Children.OfType<Button>())
                    button.MinWidth = 120;
                foreach (var button in filters.Children.OfType<Button>())
                    button.MinWidth = 75;
            }

            void Layout(int width)
            {
                var size = new Vector2(width, 535);
                foreach (var control in new[] { filters, toolbar, thread, body })
                {
                    control.InvalidateMeasure();
                    control.InvalidateArrange();
                }
                body.Measure(size);
                body.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
                var right = navigation.Parent!;
                Assert.That(thread.Position.X + thread.Width, Is.LessThanOrEqualTo(right.Position.X));
                Assert.That(right.Position.X + navigation.Position.X + navigation.Width, Is.LessThanOrEqualTo(size.X));
                foreach (var row in new[] { toolbar, filters, Field("_playerActions") })
                foreach (var button in row.Children.OfType<Button>())
                {
                    Assert.That(button.Position.X + button.Width, Is.LessThanOrEqualTo(row.Width), button.Text);
                    Assert.That(button.Position.Y + button.Height, Is.LessThanOrEqualTo(row.Height), button.Text);
                }
            }

            Load(ticket);
            Layout(1120);
            var threadWidth = thread.Width;
            Load(ticket with { Assignee = actor, AssigneeName = "Helper", Status = AhelpStatus.Claimed });
            Assert.That(toolbar.Children.OfType<Button>().Any(b => b.Text == "Передать"), Is.True);
            Layout(1120);
            Assert.That(thread.Width, Is.EqualTo(threadWidth));
            Layout(950);
            Assert.That(toolbar.Children.Last().Position.Y, Is.Positive);
            Layout(1600);
            Assert.That(toolbar.Children.Last().Position.Y, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LeadCanDecideAnotherAdminsAssignedTicketInBothModes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        await pair.Client.WaitAssertion(() =>
        {
            var actor = Guid.NewGuid();
            var ticket = new AhelpTicket(Guid.NewGuid(), 7, Guid.NewGuid(), "Player", Guid.NewGuid(), "Helper",
                AhelpStatus.Claimed, 1, Assignment: 3);
            using var window = new AhelpWindow(new BwoinkSystem(), actor, true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(AhelpWindow);
            object Field(string name) => type.GetField(name, flags)!.GetValue(window)!;
            void Load(AhelpTicket current)
            {
                var id = Guid.NewGuid();
                type.GetField("_readId", flags)!.SetValue(window, id);
                type.GetMethod("OnState", flags)!.Invoke(window, [new AhelpSnapshot(true, [current], current,
                    [], 0, operation: id, round: "round")]);
            }
            Button ActionButton(string name) =>
                ((Container) Field("_toolbar")).Children.OfType<Button>().Single(b => b.Text == name);
            window.FocusPlayer(ticket.Player);
            foreach (var forum in new[] { false, true })
            {
                var current = ticket with { Forum = forum };
                Load(current);
                Assert.That(ActionButton("Закрыть").Disabled, Is.True);
                Load(current with { Senior = true });
                foreach (var name in new[] { "Закрыть", "Решить", "Отклонить" })
                    Assert.That(ActionButton(name).Disabled, Is.False);
                var button = ActionButton("Закрыть");
                var press = (Action<BaseButton.ButtonEventArgs>)typeof(BaseButton).GetField("OnPressed", flags)!.GetValue(button)!;
                press(new BaseButton.ButtonEventArgs(button, null!));
                var reason = (LineEdit) Field("_reason");
                Assert.That(reason.Visible, Is.True);
                Assert.That(reason.PlaceHolder, Does.Contain("1 LC · Helper"));
                Load(current with { Senior = true, Assignment = 4 });
                Assert.That(reason.Visible, Is.False);
                Load(current with { Senior = true, AdminStarted = true });
                var close = ActionButton("Закрыть");
                ((Action<BaseButton.ButtonEventArgs>)typeof(BaseButton).GetField("OnPressed", flags)!.GetValue(close)!)
                    (new BaseButton.ButtonEventArgs(close, null!));
                Assert.That(reason.PlaceHolder, Does.Contain("без LC"));
                Load(current with { Senior = true, Assignment = 5 });
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MentorPanelHidesAdminControlsAndShowsOnlyRelevantActions()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        await pair.Client.WaitAssertion(() =>
        {
            using var selector = new AhelpSectionWindow(_ => { });
            Assert.That(selector.Title, Is.EqualTo("Выбор раздела"));
            selector.SetCounts(2, 1);
            var actor = Guid.NewGuid();
            var author = Guid.NewGuid();
            using var panel = new AhelpWindow(new BwoinkSystem(), actor, false, true);
            var ticket = new AhelpTicket(Guid.NewGuid(), 7, author, "Player", actor, "Helper",
                AhelpStatus.Claimed, 1, Mentor: true, Assignment: 3, Answered: true);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(AhelpWindow);
            object Field(string name) => type.GetField(name, flags)!.GetValue(panel)!;
            void Load(AhelpTicket current, MentorAccess access)
            {
                var id = Guid.NewGuid();
                type.GetField("_readId", flags)!.SetValue(panel, id);
                type.GetMethod("OnState", flags)!.Invoke(panel, [new AhelpSnapshot(true, [current], current,
                    [], 0, operation: id, round: "round", mentor: true, access: access,
                    panel: access.IsLead() ? new MentorPanel([new MentorRecipient(Guid.NewGuid(), "Former")],
                        [new MentorAssignment(5, "Former · deadmin")]) : null)]);
            }
            string[] Actions() => ((BoxContainer) Field("_toolbar")).Children.OfType<Button>().Select(b => b.Text!).ToArray();
            Load(ticket, MentorAccess.Mentor);
            Assert.That(((BoxContainer) Field("_sidebar")).Visible, Is.True);
            Assert.That(((BoxContainer) Field("_navigation")).Visible, Is.False);
            Assert.That(((Button) Field("_follow")).Visible, Is.False);
            Assert.That(Actions(), Is.EqualTo(new[] { "Вернуть в очередь" }));
            Load(ticket with { Player = actor, Assignee = author }, MentorAccess.None);
            Assert.That(Actions(), Does.Contain("Помогло · +1 LC ментору"));
            Assert.That(((BoxContainer) Field("_sidebar")).Visible, Is.False);
            Load(ticket with { Player = actor, Assignee = author, Answered = false }, MentorAccess.None);
            Assert.That(Actions(), Does.Not.Contain("Помогло · +1 LC ментору"));
            Load(ticket with { ReviewReply = 4 }, MentorAccess.Lead);
            Assert.That(Actions(), Does.Not.Contain("Закрыть · 1 LC · Helper"));
            var other = ticket with { Assignee = Guid.NewGuid(), Answered = false };
            var queue = other with { Forum = true, Player = Guid.Empty, Assignee = null,
                AssigneeName = null, Assignment = 0, Status = AhelpStatus.New };
            Load(queue, MentorAccess.Mentor);
            Assert.That(Actions(), Does.Contain("Взять"));
            Assert.That(type.GetProperty("CanWrite", flags)!.GetValue(panel), Is.True);
            Load(queue with { Excluded = true }, MentorAccess.Mentor);
            Assert.That(type.GetProperty("CanWrite", flags)!.GetValue(panel), Is.False);
            Load(queue with { Forum = false }, MentorAccess.Mentor);
            Assert.That(type.GetProperty("CanWrite", flags)!.GetValue(panel), Is.False);
            Load(other with { Forum = true }, MentorAccess.Lead);
            Assert.That(Actions(), Does.Contain("Закрыть · 1 LC · Helper").And.Not.Contain("Выплатить 1 LC…"));
            Load(other with { Assignee = null, AssigneeName = null, Status = AhelpStatus.New }, MentorAccess.Host);
            Assert.That(Actions(), Does.Contain("Завершить без LC"));
            Assert.That(Actions().Any(label => label.StartsWith("Закрыть · 1 LC")), Is.False);
            Load(other, MentorAccess.Host);
            Assert.That(((BoxContainer) Field("_tabs")).Children.OfType<Button>().Select(b => b.Text),
                Does.Contain("Смена ответственного"));
            Assert.That(Actions(), Does.Contain("Закрыть · 1 LC · Helper").And.Contain("Завершить без LC"));
            Assert.That(type.GetProperty("CanWrite", flags)!.GetValue(panel), Is.False);
            Load(other with { Escalated = true }, MentorAccess.Host);
            Assert.That(type.GetProperty("CanWrite", flags)!.GetValue(panel), Is.True);
            Load(ticket, MentorAccess.Host);
            Assert.That(Actions(), Does.Not.Contain("Закрыть · 1 LC · Helper"));
            Load(other with { ReviewReply = 4 }, MentorAccess.Lead);
            Assert.That(Actions(), Does.Contain("Закрыть · 1 LC · Helper"));
            Assert.That(type.GetProperty("CanWrite", flags)!.GetValue(panel), Is.False);
            Load(other with { Escalated = true }, MentorAccess.Lead);
            Assert.That(type.GetProperty("CanWrite", flags)!.GetValue(panel), Is.True);
            Assert.That(Actions(), Does.Contain("Закрыть · 1 LC · Helper"));
            Load(other with { Escalated = true, Answered = true, ReviewReply = 4 }, MentorAccess.Lead);
            Assert.That(Actions(), Does.Contain("Закрыть · 1 LC · Helper").And.Contain("Завершить без LC"));
            Assert.That(((Button) Field("_mentorReviewQueue")).Visible, Is.True);
            Load(ticket, MentorAccess.Lead);
            var closed = false;
            panel.TicketClosed += () => closed = true;
            type.GetMethod("OnState", flags)!.Invoke(panel, [new AhelpSnapshot(false, [], null, [], 0, mentor: true)]);
            Assert.That(closed, Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(MentorAccess.None)]
    [TestCase(MentorAccess.Mentor)]
    [TestCase(MentorAccess.Lead)]
    public async Task MentorCommandsAndRemindersRespectActiveRoles(MentorAccess role)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var server = pair.Server;
        var session = pair.Player!;
        var uid = session.UserId.UserId;
        var admins = server.ResolveDependency<IAdminManager>();
        var config = server.ResolveDependency<IConfigurationManager>();
        var console = server.ResolveDependency<IConsoleHost>();
        var db = server.ResolveDependency<IServerDbManager>();
        var system = server.System<AhelpSystem>();
        var client = pair.Client.System<BwoinkSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(AhelpSystem);
        var store = (AhelpStore)type.GetProperty("Store", flags)!.GetValue(system)!;
        var notices = new List<AhelpNotice>();
        var states = new List<AhelpSnapshot>();
        await pair.Client.WaitPost(() =>
        {
            client.TicketNotice += notices.Add;
            client.TicketSnapshot += states.Add;
        });
        await server.WaitPost(() =>
        {
            config.SetCVar(CCVars.ConsoleLoginLocal, false);
            admins.ReloadAdmin(session);
            type.GetField("_nextMaintenance", flags)!.SetValue(system, TimeSpan.MaxValue);
            config.SetCVar(CCVars.AhelpTickets, true);
        });
        await PoolManager.WaitUntil(server, () => !admins.IsAdmin(session, true));
        var lead = role == MentorAccess.Lead;
        var adminOnly = role == MentorAccess.None;
        var rank = new AdminRank
        {
            Name = adminOnly ? "Администратор" : lead ? "Главный ментор" : "Ментор",
            ShortName = "M",
            Flags = new(),
        };
        if (lead || adminOnly) rank.Flags.Add(new AdminRankFlag { Flag = adminOnly ? "ADMINHELP" : "ADMIN" });
        await db.AddAdminRankAsync(rank);
        await db.AddAdminAsync(new Admin { UserId = uid, AdminRankId = rank.Id, Flags = new() });
        if (lead || adminOnly)
        {
            await server.WaitPost(() => admins.ReloadAdmin(session));
            await PoolManager.WaitUntil(server, () => admins.IsAdmin(session));
            await Until(() => notices.Any(n => n.Mentor && !n.AdminSound));
        }
        var author = Guid.NewGuid();
        var ticket = store.Send(default, author, "Player", author, "Player", false, false,
            "private", "mentor", 1, mentor: true).Event!.Ticket.Id;
        store.Send(default, author, "Player", author, "Player", false, false, "admin", "admin", 1);

        async Task Until(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++) await pair.RunTicksSync(3);
            Assert.That(done(), Is.True);
        }
        async Task<AhelpSnapshot> Read()
        {
            var id = Guid.NewGuid();
            await pair.Client.WaitPost(() => client.SendTicket(new AhelpRequest(AhelpAction.Read, ticket,
                operation: id, mentor: true)));
            await Until(() => states.Any(s => s.Operation == id));
            return states.Single(s => s.Operation == id);
        }
        async Task Remind()
        {
            await server.WaitPost(() => type.GetMethod("Maintain", flags)!.Invoke(system, null));
            await Until(() => !(bool)type.GetField("_maintaining", flags)!.GetValue(system)!);
            await pair.RunTicksSync(4);
        }

        Assert.That((await Read()).Access, Is.EqualTo(role));
        await Remind();
        await Remind();
        Assert.That(notices.Where(n => n.Remind).Select(n => (n.Mentor, n.AdminSound)),
            Is.EqualTo(new[] { (!adminOnly, true) }));
        if (adminOnly)
        {
            await pair.CleanReturnAsync();
            return;
        }
        store.MentorChange(ticket, uid, session.Name, role, AhelpAction.Claim, "", "claim", 3);
        Assert.That((await Read()).Lines.Single().Text, Is.EqualTo("private"));
        await server.WaitPost(() => console.ExecuteCommand(session, "deadmin"));
        await Until(() => states.Any(s => !s.Enabled && s.Mentor) && store.MentorOffDuty(uid));
        Assert.That(store.Get(ticket)!.Assignee, Is.Null);
        Assert.That((await Read()).Tickets, Is.Empty);
        // The released ticket just restarted its timer. Another ticket is already overdue.
        var other = Guid.NewGuid();
        store.Send(default, other, "Other", other, "Other", false, false, "question", "waiting", 1, mentor: true);
        await server.WaitPost(() => ((System.Collections.IDictionary)type.GetField("_nextReminders", flags)!.GetValue(system)!).Clear());
        await Remind();
        Assert.That(notices.Count(n => n.Remind), Is.EqualTo(1));
        var before = notices.Count;
        await server.WaitPost(() => console.ExecuteCommand(session, "readmin"));
        await Until(() => !store.MentorOffDuty(uid) && notices.Skip(before).Any(n => n.Mentor && !n.AdminSound));
        Assert.That((await Read()).Access, Is.EqualTo(role));
        await server.WaitAssertion(() => Assert.That(admins.IsAdmin(session), Is.EqualTo(lead)));
        await Remind();
        Assert.That(notices.Count(n => n.Remind && n.Mentor && n.AdminSound), Is.EqualTo(2));
        if (!lead)
        {
            await server.WaitPost(() => console.ExecuteCommand(session, "deadmin"));
            await Until(() => store.MentorOffDuty(uid));
            await db.RemoveAdminAsync(session.UserId);
            var change = Task.CompletedTask;
            await server.WaitPost(() =>
            {
                console.ExecuteCommand(session, "readmin");
                change = ((Dictionary<Guid, Task>)type.GetField("_dutyChanges", flags)!.GetValue(system)!)[uid];
            });
            await Until(() => change.IsCompleted);
            await change;
            Assert.That(store.MentorOffDuty(uid), Is.True);
            Assert.That((await Read()).Access, Is.EqualTo(MentorAccess.None));
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RelayReturnsSettingsFromCreationEvenAfterReconfiguration()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Destructive = true });
        var server = pair.Server;
        var system = server.System<AhelpSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(AhelpSystem);
        var store = (AhelpStore) type.GetProperty("Store", flags)!.GetValue(system)!;
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        async Task<JsonElement> Call(object body)
        {
            Task<object> response = default!;
            await server.WaitPost(() =>
            {
                var request = JsonSerializer.Deserialize(JsonSerializer.Serialize(body, json),
                    type.GetNestedType("RelayRequest", flags)!, json)!;
                response = (Task<object>) type.GetMethod("Relay", flags)!.Invoke(system, new[] { request })!;
            });
            await PoolManager.WaitUntil(server, () => response.IsCompleted);
            return JsonSerializer.SerializeToElement(await response, json);
        }

        var admin = new AhelpStore.Reminders(3, 5, 10, "Queue", "Reply", "Lead", 0, 0, "Admin", 24);
        var mentor = admin with { QueueMinutes = 7, GameText = "", ReviewHours = 2 };
        async Task Configure(AhelpStore.Reminders profile)
        {
            var result = await Call(new { action = "forum-settings", adminForums = true, mentorForums = true,
                adminReminders = admin, mentorReminders = profile });
            Assert.That(result.GetProperty("reminderVersion").GetInt32(), Is.EqualTo(1));
        }

        await Configure(mentor);
        var author = Guid.NewGuid();
        var ticket = store.Send(default, author, "Player", author, "Player", false, false, "Help",
            "question", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), mentor: true).Event!.Ticket.Id;
        await Configure(admin);
        var saved = (await Call(new { action = "ticket", ticket })).GetProperty("reminders");
        Assert.That(saved.GetProperty("queueMinutes").GetInt32(), Is.EqualTo(7));
        Assert.That(saved.GetProperty("reviewHours").GetInt32(), Is.EqualTo(2));
        Assert.That(saved.GetProperty("gameDelaySeconds").GetInt32(), Is.Positive);
        Assert.That(saved.GetProperty("gameRepeatSeconds").GetInt32(), Is.Positive);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RelayRechecksBothMentorRolesBeforePaying()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Destructive = true });
        var server = pair.Server;
        var db = server.ResolveDependency<IServerDbManager>();
        var system = server.System<AhelpSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(AhelpSystem);
        var store = (AhelpStore) type.GetProperty("Store", flags)!.GetValue(system)!;
        await server.WaitPost(() => type.GetField("_nextMaintenance", flags)!.SetValue(system, TimeSpan.MaxValue));
        var author = Guid.NewGuid();
        var lead = Guid.NewGuid();
        var helper = Guid.NewGuid();
        var ticket = store.Send(default, author, "Player", author, "Player", false, false, "Help",
            "question", 1, mentor: true).Event!.Ticket.Id;
        Assert.That(store.Reserve(ticket), Is.True);
        var assignment = store.MentorChange(ticket, helper, "Helper", MentorAccess.Mentor,
            AhelpAction.Claim, "", "claim", 2).Event!.Ticket.Assignment;
        store.MentorChange(ticket, author, "Player", MentorAccess.None, AhelpAction.Escalate, "", "invite", 3);

        store.Send(ticket, author, "Player", helper, "Helper", false, false, "Answer", "answer", 3,
            mentor: true, access: MentorAccess.Mentor);

        async Task GrantRank(Guid uid, string name, string shortName)
        {
            var rank = new AdminRank { Name = name, ShortName = shortName, Flags = new() };
            await db.AddAdminRankAsync(rank);
            await db.AddAdminAsync(new Admin { UserId = uid, AdminRankId = rank.Id, Flags = new() });
        }

        async Task CompleteThroughRelay(Guid approver, Guid recipient)
        {
            var close = store.MentorChange(ticket, approver, "Lead", MentorAccess.Lead, AhelpAction.ReviewPay,
                "approved", Guid.NewGuid().ToString(), 4, assignment, recipient: recipient).Event!;
            Assert.That(close.Ticket.Assignee, Is.EqualTo(recipient));
            Task<object> response = null!;
            await server.WaitAssertion(() =>
            {
                var request = JsonSerializer.Deserialize(
                    JsonSerializer.Serialize(new { Action = "complete", Ticket = ticket, Event = close.Id }),
                    type.GetNestedType("RelayRequest", flags)!)!;
                response = (Task<object>) type.GetMethod("Relay", flags)!.Invoke(system, new[] { request })!;
            });
            await PoolManager.WaitUntil(server, () => response.IsCompleted);
            await response;
        }

        await GrantRank(lead, "Главный ментор", "L");
        await CompleteThroughRelay(lead, helper);
        Assert.That(store.Get(ticket)!.Status, Is.EqualTo(AhelpStatus.Claimed));
        Assert.That(store.Rewards(), Is.Empty);
        await GrantRank(helper, "Ментор", "M");
        await CompleteThroughRelay(Guid.NewGuid(), helper);
        Assert.That(store.Get(ticket)!.Status, Is.EqualTo(AhelpStatus.Claimed));
        Assert.That(store.Rewards(), Is.Empty);
        await CompleteThroughRelay(lead, helper);
        Assert.That(store.Rewards().Single().Ticket.Assignee, Is.EqualTo(helper));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GameLeadClosurePaysEachAssignedWalletOnceAfterRelay()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Destructive = true });
        var server = pair.Server;
        var prefs = server.ResolveDependency<IServerPreferencesManager>();
        var recipient = pair.Player!.UserId;
        await PoolManager.WaitUntil(server, () => prefs.TryGetCachedPreferences(recipient, out _), 600);
        var database = server.ResolveDependency<IServerDbManager>();
        var system = server.System<AhelpSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var store = (AhelpStore) typeof(AhelpSystem).GetProperty("Store", flags)!.GetValue(system)!;
        store.SetForumModes(true, true);
        var author = Guid.NewGuid();
        var lead = Guid.NewGuid();
        foreach (var mentor in new[] { false, true })
        {
            var balance = await database.GetLagoonCoinsAsync(recipient);
            var id = store.Send(default, author, "Player", author, "Player", false, false,
                "Question", $"question:{mentor}", 1, mentor: mentor).Event!.Ticket.Id;
            Assert.That(store.Reserve(id), Is.True);
            var claim = mentor
                ? store.MentorChange(id, recipient.UserId, "Helper", MentorAccess.Mentor,
                    AhelpAction.Claim, "", "mentor-claim", 2)
                : store.Change(id, recipient.UserId, "Helper", AhelpAction.Claim, "", "admin-claim", 2);
            var assignment = claim.Event!.Ticket.Assignment;
            var closing = mentor
                ? store.MentorChange(id, lead, "Lead", MentorAccess.Lead, AhelpAction.ReviewPay, "Reviewed",
                    "game:mentor", 3, assignment, recipient: recipient.UserId, gameDecision: true)
                : store.Change(id, lead, "Lead", AhelpAction.Close, "Reviewed", "game:admin", 3, true,
                    assignment, recipient.UserId);
            Assert.That(closing.Event!.Ticket.Status, Is.EqualTo(AhelpStatus.Closing));
            Assert.That(store.Rewards(), Is.Empty);
            store.Complete(id, 4, closing.Event.Id, MentorAccess.Lead);
            store.Complete(id, 5, closing.Event.Id, MentorAccess.Lead);
            Assert.That(store.Rewards().Single().Recipient, Is.EqualTo(recipient.UserId));
            await server.WaitAssertion(() => typeof(AhelpSystem).GetMethod("Maintain", flags)!.Invoke(system, null));
            await PoolManager.WaitUntil(server, () => store.Rewards().Length == 0, 600);
            Assert.That(await database.GetLagoonCoinsAsync(recipient), Is.EqualTo(balance + 1));
            var operations = await database.GetLagoonCoinHistoryAsync(recipient, 1);
            Assert.That(operations.Count(o => o.OperationId == $"ahelp:resolve:{id}"), Is.EqualTo(1));
        }
        await pair.CleanReturnAsync();
    }

    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public async Task MentorPaymentReachesTheSelectedWalletOnceAfterRelayCompletion(bool invited, bool reviewed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Destructive = true });
        var server = pair.Server;
        var prefs = server.ResolveDependency<IServerPreferencesManager>();
        var user = pair.Player!.UserId;
        await PoolManager.WaitUntil(server, () => prefs.TryGetCachedPreferences(user, out _), 600);
        var database = server.ResolveDependency<IServerDbManager>();
        var system = server.System<AhelpSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var store = (AhelpStore) typeof(AhelpSystem).GetProperty("Store", flags)!.GetValue(system)!;
        var author = Guid.NewGuid();
        var ticket = store.Send(default, author, "Player", author, "Player", false, false,
            "Question", "mentor-question", 1, mentor: true).Event!.Ticket.Id;
        Assert.That(store.Reserve(ticket), Is.True);
        var claim = store.MentorChange(ticket, user.UserId, "Mentor", MentorAccess.Mentor,
            AhelpAction.Claim, "", "mentor-claim", 2).Event!.Ticket.Assignment;
        if (invited)
            store.MentorChange(ticket, author, "Player", MentorAccess.None, AhelpAction.Escalate, "", "invite", 2);
        store.Send(ticket, author, "Player", user.UserId, "Mentor", false, false,
            "Answer", "mentor-answer", 3, mentor: true, access: MentorAccess.Mentor);
        // Reproduce #5527: only the previous mentor answered, the new assignee never replied.
        if (invited && !reviewed)
        {
            Assert.That(store.MentorChange(ticket, user.UserId, "Mentor", MentorAccess.Mentor,
                AhelpAction.Release, "", "mentor-return", 3, claim).Applied, Is.True);
            var next = Guid.NewGuid();
            claim = store.MentorChange(ticket, next, "New mentor", MentorAccess.Mentor,
                AhelpAction.Claim, "", "next-claim", 3).Event!.Ticket.Assignment;
            Assert.That(store.Get(ticket)!.Assignee, Is.EqualTo(next));
        }
        var balance = await database.GetLagoonCoinsAsync(user);
        var closingAt = reviewed ? 86403 : 4;
        var closing = invited
            ? store.MentorChange(ticket, Guid.NewGuid(), "Lead", MentorAccess.Lead, AhelpAction.ReviewPay, "Reviewed answer",
                "mentor-review", closingAt, claim, recipient: user.UserId, reviewReply: reviewed ? store.MarkMentorReviews(closingAt).Single().Event!.Ticket.ReviewReply : 0)
            : store.MentorChange(ticket, author, "Player", MentorAccess.None, AhelpAction.Accept, "", "mentor-accept", closingAt, claim);
        Assert.That(closing.Event!.Ticket.Status, Is.EqualTo(AhelpStatus.Closing));
        Assert.That(store.Rewards(), Is.Empty);
        store.Complete(ticket, closingAt + 1, closing.Event.Id, MentorAccess.Lead);
        store.Complete(ticket, closingAt + 2, closing.Event.Id);
        await server.WaitAssertion(() => typeof(AhelpSystem).GetMethod("Maintain", flags)!.Invoke(system, null));
        await PoolManager.WaitUntil(server, () => store.Rewards().Length == 0, 600);
        Assert.That(await database.GetLagoonCoinsAsync(user), Is.EqualTo(balance + 1));
        var operations = await database.GetLagoonCoinHistoryAsync(user, 1);
        Assert.That(operations.Count(o => o.OperationId == $"ahelp:resolve:{ticket}"), Is.EqualTo(1));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GrantedOverallIsExcludedAndRealTimeIsNotMultipliedByRates()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Destructive = true });
        var server = pair.Server;
        var prefs = server.ResolveDependency<IServerPreferencesManager>();
        var user = pair.Player!.UserId;
        await PoolManager.WaitUntil(server, () => prefs.TryGetCachedPreferences(user, out _), 600);
        await server.WaitAssertion(() =>
        {
            var database = server.ResolveDependency<IServerDbManager>();
            var tasks = server.ResolveDependency<ITaskManager>();
            var manager = server.ResolveDependency<PlayTimeTrackingManager>();
            tasks.BlockWaitOnTask(manager.UpdateTrackerTimesAsync(user,
                new System.Collections.Generic.Dictionary<string, TimeSpan> { ["Overall"] = TimeSpan.FromHours(100) }, true));
            long Read()
            {
                var result = database.GetMentorActivityTicks(user.UserId);
                tasks.BlockWaitOnTask(result);
                return result.GetAwaiter().GetResult();
            }
            Assert.That(Read(), Is.Zero);
            var day = LagoonEconomyRules.MoscowDay(DateTime.UtcNow);
            var activity = new LagoonActivity("time:mentor-test:1", TimeSpan.FromMinutes(1199).Ticks, 4, day, "1", false);
            tasks.BlockWaitOnTask(database.RecordActivityAsync(user, activity));
            tasks.BlockWaitOnTask(database.RecordActivityAsync(user, activity));
            Assert.That(Read(), Is.EqualTo(TimeSpan.FromMinutes(1199).Ticks));
            tasks.BlockWaitOnTask(database.RecordActivityAsync(user,
                new LagoonActivity("time:mentor-test:2", TimeSpan.FromMinutes(1).Ticks, 2, day, "1", false)));
            Assert.That(Read(), Is.EqualTo(TimeSpan.FromHours(20).Ticks));
        });
        await pair.CleanReturnAsync();
    }
}
