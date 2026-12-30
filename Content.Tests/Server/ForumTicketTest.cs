using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Ahelp;
using Content.Shared._DeepLagoon.Ahelp;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class ForumTicketTest
{
    private readonly Guid _author = Guid.NewGuid();
    private readonly Guid _first = Guid.NewGuid();
    private readonly Guid _second = Guid.NewGuid();
    private AhelpStore _db = default!;

    [SetUp]
    public void Start()
    {
        _db = new AhelpStore(":memory:");
        _db.SetForumModes(true, true);
    }

    [TearDown]
    public void Stop() => _db.Dispose();

    private Guid Open(bool mentor) => _db.Send(default, _author, "Player", _author, "Player", false, false,
        "question", $"new:{mentor}", 1, new AhelpStore.Attachment("file.png", "image/png", [1]), mentor: mentor).Event!.Ticket.Id;

    [TestCase(true, AhelpAction.Resolve)]
    [TestCase(true, AhelpAction.Reject)]
    [TestCase(false, AhelpAction.Resolve)]
    public void AdminStartsAssignedConversationWithoutReward(bool forum, AhelpAction action)
    {
        _db.SetForumModes(forum, true);
        var now = AhelpStore.WorkStatisticsStart + 10;
        AhelpStore.Result Start() => _db.Send(default, _author, "Player", _first, "Admin", true, false,
            "Hello", "game:start", now, roundNumber: 34);
        var first = Start().Event!;
        var t = first.Ticket;
        Assert.That(t.AdminStarted, Is.True);
        Assert.That(t.Player, Is.EqualTo(_author));
        Assert.That(t.Forum, Is.EqualTo(forum));
        Assert.That(t.RoundNumber, Is.EqualTo(34));
        Assert.That(t.Assignee, Is.EqualTo(_first));
        Assert.That(t.Status, Is.EqualTo(AhelpStatus.Claimed));
        Assert.That(t.Assignment, Is.EqualTo(first.Id));
        Assert.That(Start().Applied, Is.False);
        Assert.That(_db.RelayBatch(false, now).Events.Single(), Is.EqualTo(first));
        var inbox = _db.Read(_author, false, default, default, 0);
        Assert.That(inbox.Lines.Single().Text, Is.EqualTo("Hello"));
        Assert.That(inbox.Lines.Single().Author, Is.EqualTo(_first));
        Assert.That(_db.Send(default, _author, "Player", _second, "Other", true, false, "Follow-up", "more", now)
            .Event!.Ticket.Id, Is.EqualTo(t.Id));
        Assert.That(_db.Send(default, _author, "Player", _author, "Player", false, false, "OK", "reply", now)
            .Event!.Ticket.Assignee, Is.EqualTo(_first));
        Assert.That(_db.Change(t.Id, _first, "Admin", action, "Reason", "decision", now).Applied, Is.True);
        Assert.That(_db.Rewards(), Is.Empty);
        var work = _db.ReadWorkStatistics(now, now + 1).Counts.Single();
        Assert.That(work.Author, Is.EqualTo(_first));
        Assert.That(work.Resolved, Is.EqualTo(action == AhelpAction.Resolve ? 1 : 0));
        Assert.That(work.Rejected, Is.EqualTo(action == AhelpAction.Reject ? 1 : 0));
        Assert.That(_db.Read(_author, false, t.Id, default, 0, history: true).Lines.Select(l => l.Text),
            Is.EqualTo(new[] { "Hello", "Follow-up", "OK", "Reason" }));
    }

    [TestCase(AhelpAction.Close)]
    [TestCase(AhelpAction.Resolve)]
    public void AdminOriginSurvivesTransferRelayAndRestart(AhelpAction action)
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            Guid id;
            using (var db = new AhelpStore(path))
            {
                db.SetForumModes(true, true);
                id = db.Send(default, _author, "Player", _first, "Admin", true, false, "Hello", "first", 1).Event!.Ticket.Id;
                db.Reserve(id);
                db.Transfer(id, _first, "Admin", AhelpAction.Offer, _second, "handoff", "offer", 2);
                var accepted = db.Transfer(id, _second, "Other", AhelpAction.ConfirmTransfer, default, "", "accept", 3);
                var assigned = accepted.Event!.Ticket;
                Assert.That(assigned.Assignee, Is.EqualTo(_second));
                Assert.That(assigned.AdminStarted, Is.True);
                var decision = db.Change(id, Guid.NewGuid(), "Lead", action, "Reviewed", "done", 4,
                    true, assigned.Assignment, _second);
                Assert.That(decision.Event!.Ticket.Status, Is.EqualTo(AhelpStatus.Closing));
            }
            using var restored = new AhelpStore(path);
            Assert.That(restored.Complete(id, 5).Applied, Is.True);
            Assert.That(restored.Get(id)!.AdminStarted, Is.True);
            Assert.That(restored.Rewards(), Is.Empty);
            var next = restored.Send(default, _author, "Player", _author, "Player", false, false, "Question", "new", 6);
            var response = restored.Send(default, _author, "Player", _first, "Admin", true, false, "Reply", "re", 7);
            Assert.That(response.Event!.Ticket.AdminStarted, Is.False);
            restored.Change(next.Event!.Ticket.Id, _first, "Admin", AhelpAction.Resolve, "", "solve", 8);
            Assert.That(restored.Rewards().Single().Ticket.Id, Is.EqualTo(next.Event.Ticket.Id));
        }
        finally { System.IO.File.Delete(path); }
    }

    [Test]
    public async Task SimultaneousFirstContactsShareTheSameAssignedTicket()
    {
        AhelpStore.Result Send(Guid who) =>
            _db.Send(default, _author, "Player", who, "Admin", true, false, "Hello", $"game:{who}", 1);
        var results = await Task.WhenAll(Task.Run(() => Send(_first)), Task.Run(() => Send(_second)));
        Assert.That(results.All(r => r.Applied), Is.True);
        var first = results.Single(r => r.Claimed).Event!;
        Assert.That(_db.RelayBatch(false, 2).Tickets.Single(), Is.EqualTo(first.Ticket.Id));
        Assert.That(_db.Get(first.Ticket.Id)!.Assignee, Is.EqualTo(first.Line.Author));
        Assert.That(_db.Read(_author, false, default, default, 0).Lines.Select(l => l.Author),
            Is.EquivalentTo(new[] { _first, _second }));
    }

    [Test]
    public void OnlyPublicGameTextOrValidFileCanStartContact()
    {
        AhelpStore.Result Send(string text, AhelpStore.Attachment file = null, bool staff = false,
            bool admin = true, bool discord = false) => _db.Send(default, _author, "Player", _first, "Admin",
                admin, staff, text, "contact", 1, file, discord: discord);
        Assert.That(Send("note", staff: true).Error, Is.EqualTo("forbidden"));
        Assert.That(Send("hello", admin: false).Error, Is.EqualTo("forbidden"));
        Assert.That(Send("hello", discord: true).Error, Is.EqualTo("forbidden"));
        Assert.That(Send(" ").Error, Is.EqualTo("invalid_request"));
        Assert.That(Send("", new("image.png", AhelpLimits.Loading, [])).Error, Is.EqualTo("attachment_pending"));
        Assert.That(_db.CompleteAttachment("contact", null).Error, Is.EqualTo("missing"));
        Assert.That(_db.RelayBatch(false, 1).Tickets, Is.Empty);
        var entry = Send("", new("image.png", "image/png", [1])).Event!;
        Assert.That(entry.Ticket.AdminStarted, Is.True);
        Assert.That(_db.ReadAttachment(entry.Id, _author, false, false)!.Bytes, Is.EqualTo(new byte[] { 1 }));
    }

    [TestCase("Host", true)]
    [TestCase("Head Admin", true)]
    [TestCase("Хост", true)]
    [TestCase("Главный администратор", true)]
    [TestCase("Game Admin", false)]
    [TestCase("Главный ментор", false)]
    [TestCase(null, false)]
    public void GameLeadRankIsExplicit(string? rank, bool expected)
        => Assert.That(AhelpSystem.IsHelpLeadRank(rank), Is.EqualTo(expected));

    [TestCase(true, AhelpAction.Resolve, AhelpStatus.Resolved, true)]
    [TestCase(true, AhelpAction.Close, AhelpStatus.Closed, true)]
    [TestCase(false, AhelpAction.Close, AhelpStatus.Closed, true)]
    [TestCase(false, AhelpAction.Resolve, AhelpStatus.Resolved, true)]
    [TestCase(true, AhelpAction.Reject, AhelpStatus.Rejected, false)]
    public void GameLeadClosesForCurrentAdmin(bool forum, AhelpAction action, AhelpStatus status, bool paid)
    {
        _db.SetForumModes(forum, forum);
        var id = Open(false);
        var claim = _db.Change(id, _first, "Helper", AhelpAction.Claim, "", "take", 2).Event!.Ticket;
        Assert.That(claim.Assignment, Is.Positive);
        AhelpStore.Result Decide(string reason, bool lead = true) => _db.Change(id, _second, "Lead", action,
            reason, "decision", 3, lead, claim.Assignment, _first);
        Assert.That(Decide("reason", false).Applied, Is.False);
        Assert.That(Decide("").Error, Is.EqualTo("reason_required"));
        if (forum) _db.Reserve(id);
        var close = Decide("reason");
        Assert.That(close.Applied, Is.True);
        Assert.That(close.Event!.Line.Author, Is.EqualTo(_second));
        if (forum)
        {
            Assert.That(_db.Rewards(), Is.Empty);
            _db.Complete(id, 4);
        }
        Assert.That(_db.Get(id)!.Status, Is.EqualTo(status));
        Assert.That(_db.Get(id)!.Assignee, Is.EqualTo(_first));
        Assert.That(Decide("retry").Applied, Is.False);
        Assert.That(_db.Rewards(), Has.Length.EqualTo(paid ? 1 : 0));
        if (!paid) return;
        var reward = _db.Rewards().Single();
        Assert.That(reward.Recipient, Is.EqualTo(_first));
        _db.MarkReward(reward.Id);
        Assert.That(_db.Rewards(), Is.Empty);
    }

    [Test]
    public void TransferInvalidatesGameDecisionEvenWhenAssigneeReturns()
    {
        var id = Open(false);
        var claim = _db.Change(id, _first, "Helper", AhelpAction.Claim, "", "take", 2).Event!.Ticket;
        _db.Transfer(id, _first, "Helper", AhelpAction.Release, default, "release", "release", 3);
        _db.Change(id, _first, "Helper", AhelpAction.Claim, "", "retake", 4);
        Assert.That(_db.Change(id, _second, "Lead", AhelpAction.Close, "reason", "old", 5, true,
            claim.Assignment, _first).Error, Is.EqualTo("assignment_changed"));
        Assert.That(_db.Change(id, _second, "Lead", AhelpAction.Close, "reason", "discord", 6, true).Applied, Is.True);
        Assert.That(_db.Rewards(), Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void NoAwardForUnassignedOrOwnClosure(bool claimed)
    {
        var id = Open(false);
        if (claimed) _db.Change(id, _first, "Lead", AhelpAction.Claim, "", "take", 2);
        var current = _db.Get(id)!;
        Assert.That(_db.Change(id, _first, "Lead", AhelpAction.Close, "reason", "close", 3,
            true, current.Assignment, current.Assignee.GetValueOrDefault()).Applied, Is.True);
        Assert.That(_db.Rewards(), Is.Empty);
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void MentorGameLeadPaysOnlyAssigneeWithoutReply(bool forum, bool relay)
    {
        _db.SetForumModes(forum, forum);
        var id = Open(true);
        var assigned = _db.MentorChange(id, _first, "Helper", MentorAccess.Mentor,
            AhelpAction.Claim, "", "take", 2).Event!.Ticket;
        AhelpStore.Result Pay(Guid recipient, bool discord = false) => _db.MentorChange(id, _second, "Lead",
            MentorAccess.Lead, AhelpAction.ReviewPay, "reason", "decision", 3, assigned.Assignment,
            discord: discord, recipient: recipient, gameDecision: !discord);
        Assert.That(Pay(Guid.NewGuid()).Error, Is.EqualTo("assignment_changed"));
        Assert.That(Pay(_first, true).Applied, Is.False);
        if (relay) _db.Reserve(id);
        var close = Pay(_first);
        Assert.That(close.Applied, Is.True);
        if (relay)
        {
            Assert.That(_db.Rewards(), Is.Empty);
            _db.Complete(id, 4, close.Event!.Id, MentorAccess.Lead);
        }
        var reward = _db.Rewards().Single();
        Assert.That(reward.Line.Author, Is.EqualTo(_second));
        Assert.That(reward.Recipient, Is.EqualTo(_first));
        Assert.That(Pay(_first).Applied, Is.False);
        _db.MarkReward(reward.Id);
        Assert.That(_db.Rewards(), Is.Empty);
    }

    private static AhelpStore.Reminders Example(string text, int seconds, int hours = 24)
        => new(3, 5, 10, "Queue", "Assignee", "Lead", seconds, 99, text, hours);

    [Test]
    public void ChangesApplyAtCreationAndSurviveReopeningTheStore()
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            var old = Example("Old", 60, 2);
            var next = Example("New", 30, 4);
            var other = Guid.NewGuid();
            Guid id;
            using (var db = new AhelpStore(path))
            {
                db.SetForumModes(true, true, next, old);
                id = db.Send(default, _author, "Player", _author, "Player", false, false,
                    "question", "q1", 1, mentor: true).Event!.Ticket.Id;
                db.SetForumModes(true, true, next, next);
            }
            using var reopened = new AhelpStore(path);
            var second = reopened.Send(default, other, "Other", other, "Other", false, false,
                "question", "q2", 2, mentor: true).Event!.Ticket.Id;
            Assert.That(reopened.TicketReminders(id), Is.EqualTo(old));
            Assert.That(reopened.TicketReminders(second), Is.EqualTo(next));
            Assert.That(reopened.GameReminders(31, 180, 180), Is.Empty);
            var due = reopened.GameReminders(32, 180, 180).Single();
            Assert.That(due.Text, Is.EqualTo("New"));
            Assert.That(due.RepeatSeconds, Is.EqualTo(99));
            Assert.That(due.Excluded, Does.Contain(other));
            Assert.That(reopened.GameReminders(61, 180, 180).Select(x => x.Text), Is.EquivalentTo(new[] { "Old", "New" }));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Test]
    public void ForwardUsesCurrentAdminSettingsAndPreservesMentorDeadline()
    {
        var mentor = Example("Mentor", 15, 2);
        var admin = Example("Admin", 40);
        _db.SetForumModes(true, true, mentor, mentor);
        var id = Open(true);
        _db.SetForumModes(true, true, admin, Example("Changed", 30, 1));
        var target = _db.Forward(id, _author, "Player", "forward", 2, 1).Event!.Ticket.Id;
        Assert.That(_db.TicketReminders(target), Is.EqualTo(admin));
        Assert.That(_db.TicketReminders(id), Is.EqualTo(mentor));
        Assert.That(_db.GameReminders(41, 180, 180).Single().Mentor, Is.True);
        Assert.That(_db.GameReminders(42, 180, 180), Has.Length.EqualTo(2));
        _db.MentorChange(id, _first, "First", MentorAccess.Mentor, AhelpAction.Claim, "", "claim", 43);
        _db.Send(id, _author, "Player", _first, "First", false, false,
            "answer", "reply", 50, mentor: true, access: MentorAccess.Mentor);
        Assert.That(_db.MarkMentorReviews(7249), Is.Empty);
        var review = _db.MarkMentorReviews(7250).Single().Event!.Ticket;
        Assert.That(review.Id, Is.EqualTo(id));
        _db.SetForumModes(true, true, admin, Example("Longer", 30, 72));
        Assert.That(_db.MentorChange(id, _second, "Lead", MentorAccess.Lead, AhelpAction.ReviewClose,
            "done", "finish", 7251, review.Assignment, reviewReply: review.ReviewReply).Error, Is.Empty);
    }

    [Test]
    public void BadRemindersCannotPartiallySwitchRoutes()
    {
        var settings = Example("Mentor", 60);
        _db.SetForumModes(false, true, settings, settings);
        Assert.Throws<ArgumentException>(() => _db.SetForumModes(true, false, settings, settings with { ReviewHours = 0 }));
        Assert.Throws<ArgumentException>(() => _db.SetForumModes(true, false, settings with { LeadMinutes = 5 }, settings));
        Assert.That(_db.Get(Open(false))!.Forum, Is.False);
        Assert.That(_db.TicketReminders(Open(true)), Is.EqualTo(settings));
    }

    [Test]
    public void ReadingAndInternalNotesDoNotClaimButOfficialRepliesDo()
    {
        var id = Open(true);
        var data = _db.Read(_first, false, id, default, 0, mentor: true, access: MentorAccess.Mentor);
        Assert.That(data.Selected!.Player, Is.EqualTo(Guid.Empty));
        Assert.That(data.Lines.Single().Text, Is.EqualTo("question"));
        Assert.That(data.Lines.Single().Author, Is.EqualTo(Guid.Empty));
        Assert.That(_db.ReadAttachment(data.Lines[0].Id, _first, false, false, MentorAccess.Mentor), Is.Not.Null);
        Assert.That(_db.ReadAttachment(data.Lines[0].Id, _second, false, false), Is.Null);
        Assert.That(_db.Get(id)!.Assignee, Is.Null);
        var a = Open(false);
        _db.Send(a, _author, "Player", _first, "Admin", true, true, "internal", "note", 2);
        Assert.That(_db.Get(a)!.Assignee, Is.Null);
        Assert.That(_db.Send(a, _author, "Player", _first, "Admin", true, false, "reply", "reply", 3).Claimed, Is.True);
        Assert.That(_db.Get(a)!.Assignee, Is.EqualTo(_first));
        Assert.That(_db.Read(_author, false, a, _author, 0).Lines.Select(x => x.Text),
            Does.Contain("reply").And.Not.Contain("internal"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task GameAndDiscordRepliesClaimOnceAndKeepBothMessages(bool mentor)
    {
        var id = Open(mentor);
        AhelpStore.Result Reply(Guid actor, string origin, bool discord) =>
            _db.Send(id, _author, "Player", actor, "Helper", !mentor, false, origin, origin, 2,
                mentor: mentor, access: mentor ? MentorAccess.Mentor : MentorAccess.None, discord: discord);
        var replies = await Task.WhenAll(Task.Run(() => Reply(_first, "game", false)),
            Task.Run(() => Reply(_second, "discord", true)));
        Assert.That(replies.All(r => r.Applied), Is.True);
        var first = replies.Single(r => r.Claimed).Event!;
        var ticket = _db.Get(id)!;
        Assert.That(ticket.Assignee, Is.EqualTo(first.Line.Author));
        Assert.That(ticket.Assignment, Is.EqualTo(_db.GetEvent(first.Origin + ":claim")!.Id));
        Assert.That(ticket.Status, Is.EqualTo(AhelpStatus.Claimed));
        Assert.That(ticket.Answered, Is.EqualTo(mentor));
        Assert.That(Reply(_first, "game", false).Applied, Is.False);
        Assert.That(Reply(_second, "discord", true).Applied, Is.False);
        var history = _db.History(ticket.Number, 0).Reverse().ToArray();
        Assert.That(history.Select(e => e.Kind), Is.EqualTo(new[] { "created", "claimed", "message", "message" }));
        Assert.That(history[2].Id, Is.EqualTo(first.Id));
        Assert.That(_db.Rewards(), Is.Empty);
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void OnlyAValidFileOrCaptionCanTakeATicket(bool mentor, bool caption)
    {
        var id = Open(mentor);
        AhelpStore.Result Send(AhelpStore.Attachment file) =>
            _db.Send(id, _author, "Player", _first, "Helper", !mentor, false, caption ? "caption" : "",
                "upload", 2, file, mentor: mentor, access: mentor ? MentorAccess.Mentor : MentorAccess.None);
        var pending = Send(new AhelpStore.Attachment("file.png", AhelpLimits.Loading, []));
        if (caption)
        {
            Assert.That(pending.Claimed, Is.True);
            _db.CompleteAttachment("upload", null);
            Assert.That(_db.GetEvent("upload")!.Line.Text, Is.EqualTo("caption"));
        }
        else
        {
            Assert.That(pending.Error, Is.EqualTo("attachment_pending"));
            Assert.That(_db.CompleteAttachment("upload", null).Error, Is.EqualTo("missing"));
            Assert.That(_db.GetEvent("upload:claim"), Is.Null);
            Assert.That(_db.Get(id)!.Assignee, Is.Null);
            Assert.That(Send(new AhelpStore.Attachment("file.png", "image/png", [1])).Claimed, Is.True);
        }
        Assert.That(_db.Get(id)!.Assignee, Is.EqualTo(_first));
        Assert.That(_db.Get(id)!.Answered, Is.EqualTo(mentor));
    }

    [Test]
    public void HiddenQueueKeepsManualClaimAndLegacyAdminCanTakeByReply()
    {
        _db.SetForumModes(false, false);
        var id = Open(true);
        Assert.That(_db.Send(id, _author, "Player", _first, "Other", false, false, "hello", "hidden", 2,
            mentor: true, access: MentorAccess.Mentor).Error, Is.EqualTo("forbidden"));
        Assert.That(_db.Get(id)!.Assignee, Is.Null);
        Assert.That(_db.Send(id, _author, "Player", _second, "Lead", false, false, "hello", "lead", 3,
            mentor: true, access: MentorAccess.Lead).Claimed, Is.True);
        Assert.That(_db.Send(Open(false), _author, "Player", _first, "Admin", true, false,
            "hello", "admin", 3).Claimed, Is.True);
    }

    [Test]
    public void AssignmentSurvivesDutyAndRespondersCanBeChosen()
    {
        var id = Open(true);
        _db.MentorChange(id, _first, "First", MentorAccess.Mentor, AhelpAction.Claim, "", "claim", 2);
        _db.SetMentorOffDuty(_first, true, 3);
        Assert.That(_db.Get(id)!.Assignee, Is.EqualTo(_first));
        Assert.That(_db.Send(id, _author, "Player", _second, "Other", false, false, "reply", "answer", 4,
            mentor: true, access: MentorAccess.Mentor).Error, Is.Empty);
        var player = _db.Read(_author, false, id, default, 0, mentor: true);
        Assert.That(player.Panel!.History, Is.Empty);
        Assert.That(player.Panel.Recipients.Single().Id, Is.EqualTo(_second));
        var result = _db.MentorChange(id, _author, "Player", MentorAccess.None, AhelpAction.Accept, "", "yes", 5,
            player.Selected!.Assignment, recipient: _second);
        Assert.That(result.Error, Is.Empty);
        Assert.That(_db.Rewards().Single().Recipient, Is.EqualTo(_second));
        Assert.That(_db.Read(_second, false, id, default, 0, history: true, mentor: true, access: MentorAccess.Mentor).Lines, Is.Not.Empty);
    }

    [Test]
    public void ExcludedMentorCannotTakeOrReplyFromDiscord()
    {
        var id = Open(true);
        _db.MentorChange(id, _first, "First", MentorAccess.Mentor, AhelpAction.Claim, "", "claim", 2);
        _db.MentorChange(id, _author, "Player", MentorAccess.None, AhelpAction.Release, "", "release", 3, _db.Get(id)!.Assignment);
        Assert.That(_db.MentorChange(id, _first, "First", MentorAccess.Mentor, AhelpAction.Claim, "", "retry", 4).Error, Is.EqualTo("forbidden"));
        Assert.That(_db.Send(id, _author, "Player", _first, "Former", false, false, "reply", "early", 4,
            mentor: true, access: MentorAccess.Mentor, discord: true).Error, Is.EqualTo("forbidden"));
        Assert.That(_db.Get(id)!.Assignee, Is.Null);
        _db.MentorChange(id, _second, "Second", MentorAccess.Mentor, AhelpAction.Claim, "", "second", 5);
        Assert.That(_db.Send(id, _author, "Player", _first, "Former", false, false, "reply", "attempt", 6,
            mentor: true, access: MentorAccess.Mentor, discord: true).Error, Is.EqualTo("forbidden"));
    }

    [Test]
    public void TransferAndInterventionPayOnlyResponsible()
    {
        var id = Open(false);
        _db.Change(id, _first, "First", AhelpAction.Claim, "", "claim", 2);
        _db.Transfer(id, _first, "First", AhelpAction.Offer, _second, "end shift", "offer", 3);
        Assert.That(_db.Get(id)!.Assignee, Is.EqualTo(_first));
        _db.Transfer(id, _second, "Second", AhelpAction.ConfirmTransfer, default, "", "transfer", 4);
        Assert.That(_db.Get(id)!.Assignee, Is.EqualTo(_second));
        _db.Change(id, _first, "Lead", AhelpAction.Resolve, "checked", "decision", 5, lead: true);
        Assert.That(_db.Rewards().Single().Recipient, Is.EqualTo(_second));
    }

    [Test]
    public void NewRoundLeavesMentorButQueuesAdminClosure()
    {
        var m = Open(true);
        var a = Open(false);
        _db.ResetRound("next", 7);
        Assert.That(_db.Get(m)!.Status, Is.EqualTo(AhelpStatus.New));
        Assert.That(_db.Get(a)!.Status, Is.EqualTo(AhelpStatus.Closed));
        foreach (var e in _db.Pending(8))
            _db.Ack(e.Id, true, 0);
        Assert.That(_db.Pending(8).Any(e => e.Ticket.Id == a && e.Kind == "finished"), Is.True);
        Assert.That(_db.Rewards(), Is.Empty);
    }

    [Test]
    public void LateAttachmentStaysOnConfirmedCopy()
    {
        var m = Open(true);
        var pending = _db.Send(m, _author, "Player", _author, "Player", false, false, "image", "loading", 2,
            new AhelpStore.Attachment("file.png", AhelpLimits.Loading, []), mentor: true);
        _db.Forward(m, _author, "Player", "forward", 3, 10);
        _db.CompleteAttachment("loading", new AhelpStore.Attachment("file.png", "image/png", [4]));
        var copy = _db.GetEvent($"copy:{pending.Event!.Id}");
        Assert.That(_db.ReadAttachment(copy!.Id, _author, false, false)!.Bytes, Is.EqualTo(new byte[] { 4 }));
    }

    [Test]
    public void CopyIsOneTimeAndDoesNotCloseEitherDialog()
    {
        var m = Open(true);
        var a = Open(false);
        _db.SetForumModes(false, false);
        Assert.That(_db.Get(m)!.Forum, Is.True);
        Assert.That(_db.Forward(m, _author, "Player", "forward", 3, 10).Event!.Ticket.Id, Is.EqualTo(a));
        Assert.That(_db.Forward(m, _author, "Player", "again", 4, 10).Error, Is.EqualTo("already_forwarded"));
        _db.Send(m, _author, "Player", _author, "Player", false, false, "later", "later", 5, mentor: true);
        Assert.That(_db.Read(_author, false, a, _author, 0).Lines.Select(x => x.Text), Does.Not.Contain("later"));
        Assert.That(_db.Get(m)!.Status, Is.EqualTo(AhelpStatus.New));
    }
}
