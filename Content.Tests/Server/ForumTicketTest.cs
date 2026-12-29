using System;
using System.Linq;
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
    public void ReadBeforeClaimIsAnonymousAndNoAutoClaim()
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
        Assert.That(_db.Send(a, _author, "Player", _first, "Admin", true, false, "reply", "reply", 3).Error, Is.EqualTo("not_claimed"));
        Assert.That(_db.Read(_author, false, a, _author, 0).Lines.Select(x => x.Text), Does.Not.Contain("internal"));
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
