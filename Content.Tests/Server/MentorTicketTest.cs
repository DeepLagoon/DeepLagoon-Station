using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Ahelp;
using Content.Shared._DeepLagoon.Ahelp;
using NUnit.Framework;

namespace Content.Tests.Server;

[TestFixture]
public sealed class MentorTicketTest
{
    private readonly Guid _author = Guid.NewGuid();
    private readonly Guid _helper = Guid.NewGuid();
    private readonly Guid _lead = Guid.NewGuid();
    private AhelpStore _store = default!;
    private Guid _id;

    [SetUp]
    public void Start()
    {
        _store = new AhelpStore(":memory:");
        _id = _store.Send(default, _author, "Player", _author, "Player", false, false, "help", "new", 1,
            new AhelpStore.Attachment("file.png", "image/png", [1]), mentor: true).Event!.Ticket.Id;
    }

    [TearDown]
    public void End() => _store.Dispose();

    private AhelpStore.Result Act(Guid user, AhelpAction action, long assignment = 0, string text = "")
        => _store.MentorChange(_id, user, "Actor", user == _lead ? MentorAccess.Lead : MentorAccess.Mentor,
            action, text, Guid.NewGuid().ToString(), 10, assignment, recipient: action == AhelpAction.ReviewPay ? _helper : default);

    private AhelpStore.Result Answer(Guid user)
        => _store.Send(_id, _author, "Player", user, "Helper", false, false, "answer", Guid.NewGuid().ToString(),
            9, mentor: true, access: MentorAccess.Mentor);

    [TestCase(true)]
    [TestCase(false)]
    public void FormerResponderCanBePaidWithoutChangingTheAssignment(bool queued)
    {
        Assert.That(_store.Reserve(_id), Is.True);
        var first = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Answer(_helper);
        Act(_author, AhelpAction.Escalate);
        Assert.That(Act(_helper, AhelpAction.Release, first).Applied, Is.True);
        var current = Guid.NewGuid();
        var assignment = queued ? 0 : Act(current, AhelpAction.Claim).Event!.Ticket.Assignment;
        var panel = _store.Read(_lead, false, _id, default, 0, mentor: true, access: MentorAccess.Lead).Panel!;
        Assert.That(panel.Recipients.Single().Id, Is.EqualTo(_helper));
        Assert.That(panel.History[1].Description, Does.Contain("Возврат ментором"));
        Assert.That(_store.Read(_author, false, _id, default, 0, mentor: true).Panel, Is.Null);
        Assert.That(_store.Read(current, false, _id, default, 0, mentor: true, access: MentorAccess.Mentor).Panel, Is.Null);
        Assert.That(_store.MentorChange(_id, _lead, "Lead", MentorAccess.Lead, AhelpAction.ReviewPay, "test",
            "wrong", 20, assignment, recipient: current).Error, Is.EqualTo("recipient_unavailable"));
        Assert.That(_store.MentorChange(_id, _helper, "Helper", MentorAccess.Host, AhelpAction.ReviewPay, "test",
            "self", 20, assignment, recipient: _helper).Error, Is.EqualTo("self_approval"));
        var closing = Act(_lead, AhelpAction.ReviewPay, assignment, "approved").Event!;
        Assert.That(_store.PendingMentorPayment(_id)!.Recipient, Is.EqualTo(_helper));
        Assert.That(_store.Rewards(), Is.Empty);
        _store.Complete(_id, 30, closing.Id, MentorAccess.Lead);
        _store.Complete(_id, 31, closing.Id, MentorAccess.Lead);
        var reward = _store.Rewards().Single();
        Assert.That(reward.Recipient, Is.EqualTo(_helper));
        Assert.That(reward.Ticket.Assignment, Is.EqualTo(assignment));
        Assert.That(reward.Ticket.Assignee, Is.EqualTo(queued ? (Guid?) null : current));
    }

    [Test]
    public void DeadminPreservesPastAnswersAndDoesNotResetTheReview()
    {
        var first = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Answer(_helper);
        var review = _store.MarkMentorReviews(86412).Single().Event!.Ticket.ReviewReply;
        Assert.That(_store.SetMentorOffDuty(_helper, true, 86413), Is.Empty);
        Assert.That(_store.Get(_id)!.ReviewReply, Is.EqualTo(review));
        _store.SetMentorOffDuty(_helper, false, 86414);
        Act(_author, AhelpAction.Release, first);
        var next = Act(_helper, AhelpAction.Claim).Event!.Ticket;
        Assert.That(next.Answered, Is.False);
        Assert.That(_store.SetMentorOffDuty(_helper, true, 86415), Is.Empty);
        Assert.That(_store.Get(_id)!.Assignment, Is.EqualTo(next.Assignment));
        Assert.That(_store.MentorChange(_id, _lead, "Host", MentorAccess.Host, AhelpAction.ReviewPay, "helped",
            "approve", 86416, next.Assignment, recipient: _helper).Applied, Is.True);
        Assert.That(_store.Rewards().Single().Recipient, Is.EqualTo(_helper));
    }

    [Test]
    public void QueuedPaymentReturnsToQueueIfApprovalFails()
    {
        _store.Reserve(_id);
        var assignment = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Answer(_helper);
        Act(_helper, AhelpAction.Release, assignment);
        var close = _store.MentorChange(_id, _lead, "Host", MentorAccess.Host, AhelpAction.ReviewPay, "helped",
            "approve", 19, recipient: _helper).Event!;
        _store.Complete(_id, 20, close.Id, MentorAccess.Lead);
        Assert.That(_store.Get(_id)!.Status, Is.EqualTo(AhelpStatus.New));
        Assert.That(_store.Rewards(), Is.Empty);
    }

    [Test]
    public void OnlyCompletedAttachmentsAndNonEmptyRepliesQualify()
    {
        Act(_helper, AhelpAction.Claim);
        Act(_author, AhelpAction.Escalate);
        var host = Guid.NewGuid();
        _store.Send(_id, _author, "Player", _lead, "Lead", false, false, "", "discord:attachment", 12,
            new AhelpStore.Attachment("file.png", AhelpLimits.Loading, []), mentor: true, access: MentorAccess.Lead, discord: true);
        MentorPanel Panel() => _store.Read(host, false, _id, default, 0, mentor: true, access: MentorAccess.Host).Panel!;
        Assert.That(Panel().Recipients, Is.Empty);
        _store.CompleteAttachment("discord:attachment", new AhelpStore.Attachment("file.png", "image/png", [1]));
        Assert.That(Panel().Recipients.Single().Id, Is.EqualTo(_lead));
        Assert.That(_store.SetMentorOffDuty(_helper, true, 14), Has.Length.EqualTo(1));
        Assert.That(Panel().History.Last().Description, Does.Contain("deadmin"));
    }

    [Test]
    public void ReminderQueuesHaveIndependentCutoffsAndAssignments()
    {
        Assert.That(_store.ReminderAssignees(100), Is.Null);
        Assert.That(_store.MentorReminderExclusions(0), Is.Null);
        Assert.That(_store.MentorReminderExclusions(1), Is.EquivalentTo(new[] { _author }));
        var adminTicket = _store.Send(default, _author, "Player", _author, "Player", false, false,
            "admin", "admin", 3).Event!.Ticket.Id;
        _store.Change(adminTicket, _lead, "Admin", AhelpAction.Claim, "", "admin-claim", 4);
        Assert.That(_store.MentorReminderExclusions(5), Does.Not.Contain(_lead));
        Assert.That(Act(_helper, AhelpAction.Claim).Applied, Is.True);
        Assert.That(_store.MentorReminderExclusions(10), Is.Null);

        var other = Guid.NewGuid();
        _store.Send(default, other, "Other", other, "Other", false, false, "help", "other", 11, mentor: true);
        _store.Send(default, other, "Other", other, "Other", false, false, "admin", "more", 11);
        Assert.That(_store.MentorReminderExclusions(11), Is.EquivalentTo(new[] { other, _helper }));
        Assert.That(_store.ReminderAssignees(11), Is.EquivalentTo(new[] { _lead }));
        _store.SetMentorOffDuty(_helper, true, 20);
        Assert.That(_store.MentorReminderExclusions(19), Is.EquivalentTo(new[] { other }));
        Assert.That(_store.MentorReminderExclusions(20), Is.Empty);
        Assert.That(_store.ReminderAssignees(20), Is.EquivalentTo(new[] { _lead }));
    }

    [TestCase(MentorAccess.Mentor)]
    [TestCase(MentorAccess.Lead)]
    public void DeadminReleasesOnlyUnansweredTicketsAndKeepsDiscordAndPlayerAccess(MentorAccess role)
    {
        var user = role == MentorAccess.Lead ? _lead : _helper;
        var assignment = Act(user, AhelpAction.Claim).Event!.Ticket.Assignment;
        Assert.That(Answer(user).Applied, Is.True);
        var other = Guid.NewGuid();
        var second = _store.Send(default, other, "Other", other, "Other", false, false,
            "question", "second", 11, mentor: true).Event!.Ticket.Id;
        _store.MentorChange(second, user, "Actor", role, AhelpAction.Claim, "", "claim-more", 12);
        var admin = _store.Send(default, _author, "Player", _author, "Player", false, false,
            "admin", "unrelated", 13).Event!.Ticket.Id;
        _store.Change(admin, user, "Admin", AhelpAction.Claim, "", "admin-claim", 14);

        var released = _store.SetMentorOffDuty(user, true, 15);
        Assert.That(released.Select(r => r.Event!.Ticket.Id), Is.EquivalentTo(new[] { second }));
        Assert.That(released.All(r => r.Event!.Kind == "released" &&
            r.Event.Ticket is { Status: AhelpStatus.New, Assignee: null, Assignment: 0, Answered: false }), Is.True);
        Assert.That(_store.Get(admin)!.Assignee, Is.EqualTo(user));
        Assert.That(_store.Get(_id)!.Assignment, Is.EqualTo(assignment));
        Assert.That(_store.SetMentorOffDuty(user, true, 16), Is.Empty);
        Assert.That(_store.Unread(user, false, role), Is.EqualTo((0, 0)));
        Assert.That(_store.Read(user, false, _id, default, 0, mentor: true, access: role).Tickets, Is.Empty);
        Assert.That(_store.ReadAttachment(1, user, false, false, role), Is.Null);
        Assert.That(Act(user, AhelpAction.Claim).Applied, Is.False);
        Assert.That(_store.MentorChange(second, user, "Actor", role, AhelpAction.Claim, "", "discord:claim", 17,
            discord: true).Applied, Is.True);
        Assert.That(_store.SetMentorOffDuty(user, true, 17), Is.Empty);
        Assert.That(Answer(user).Applied, Is.False);
        Assert.That(_store.Read(user, false, _id, default, 0, mentor: true, access: role).Lines, Is.Empty);
        Assert.That(_store.Send(_id, _author, "Player", user, "Actor", false, false,
            "discord", "discord:answer", 18, mentor: true, access: role, discord: true).Applied, Is.True);
        var own = _store.Send(default, user, "Player", user, "Player", false, false,
            "own question", "own", 19, mentor: true).Event!.Ticket.Id;
        Assert.That(_store.Read(user, false, own, default, 0, mentor: true, access: role).Lines.Single().Text,
            Is.EqualTo("own question"));
        _store.SetMentorOffDuty(user, false, 20);
        Assert.That(_store.ReadAttachment(1, user, false, false, role), Is.Not.Null);
        Assert.That(_store.Read(user, false, _id, default, 0, mentor: true, access: MentorAccess.None).Lines, Is.Empty);
        Assert.That(_store.Rewards(), Is.Empty);
    }

    [Test]
    public void SeparateQueuesAndPrivatePayloads()
    {
        var adminTicket = _store.Send(default, _author, "Player", _author, "Player", false, false,
            "private", "other", 2).Event!.Ticket;
        var queue = _store.Read(_helper, false, _id, default, 0, mentor: true, access: MentorAccess.Mentor);
        Assert.That(queue.Tickets.Single().Player, Is.EqualTo(Guid.Empty));
        Assert.That(queue.Tickets.Single().PlayerName, Is.Empty);
        Assert.That(queue.Lines, Is.Empty);
        Assert.That(_store.Read(_helper, true, _id, default, 0).Lines, Is.Empty);
        Assert.That(_store.Read(_helper, true, adminTicket.Id, default, 0, mentor: true, access: MentorAccess.Lead).Lines, Is.Empty);
        Assert.That(_store.ReadAttachment(1, _helper, true, false, MentorAccess.Mentor), Is.Null);
        Assert.That(_store.Pending(4, false).Single().Ticket.Id, Is.EqualTo(adminTicket.Id));
        Assert.That(_store.Unread(_helper, false, MentorAccess.Mentor), Is.EqualTo((0, 1)));
        Assert.That(Act(_author, AhelpAction.Claim).Applied, Is.False);
        Assert.That(Answer(_helper).Applied, Is.False);
        Assert.That(_store.Change(_id, _helper, "A", AhelpAction.Claim, "", "fake", 3).Applied, Is.False);
        Assert.That(Act(_helper, AhelpAction.Claim).Applied, Is.True);
        Assert.That(_store.ReadAttachment(1, _helper, false, false, MentorAccess.Mentor), Is.Not.Null);
        Assert.That(_store.Read(_helper, false, _id, default, 0, mentor: true, access: MentorAccess.Mentor).Lines.Single().Text, Is.EqualTo("help"));
        Assert.That(_store.Unread(_helper, false, MentorAccess.Mentor), Is.EqualTo((0, 0)));
        Assert.That(_store.Read(_author, false, default, default, 0).Selected!.Id, Is.EqualTo(adminTicket.Id));
    }

    [Test]
    public async Task OnlyCurrentAnswerCanEarnOneRewardEvenOnParallelConfirmation()
    {
        var first = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Assert.That(Act(_author, AhelpAction.Accept, first).Applied, Is.False);
        Assert.That(Answer(_helper).Applied, Is.True);
        Assert.That(Act(_helper, AhelpAction.Accept, first).Applied, Is.False);
        Assert.That(Act(_helper, AhelpAction.Close, first).Applied, Is.False);
        Assert.That(Act(_helper, AhelpAction.Resolve, first, "done").Applied, Is.False);
        Assert.That(Act(_author, AhelpAction.Release, first).Applied, Is.True);
        Assert.That(_store.ReadAttachment(1, _helper, false, false, MentorAccess.Mentor), Is.Null);
        var second = Act(_lead, AhelpAction.Claim).Event!.Ticket.Assignment;
        Assert.That(Act(_author, AhelpAction.Accept, second).Applied, Is.False);
        Assert.That(Answer(_lead).Applied, Is.True);
        Assert.That(Act(_lead, AhelpAction.Resolve, second, "done").Applied, Is.False);
        Assert.That(Act(_author, AhelpAction.Accept, first).Applied, Is.False);
        var both = await Task.WhenAll(Task.Run(() => Act(_author, AhelpAction.Accept, second)),
            Task.Run(() => Act(_author, AhelpAction.Accept, second)));
        Assert.That(both.Count(result => result.Applied), Is.EqualTo(1));
        var reward = _store.Rewards().Single();
        Assert.That(reward.Ticket.Assignee, Is.EqualTo(_lead));
        Assert.That(reward.Line.Author, Is.EqualTo(_author));
        _store.MarkReward(reward.Id);
        Assert.That(_store.Rewards(), Is.Empty);
        Assert.That(_store.Read(_helper, false, _id, default, 0, history: true, mentor: true, access: MentorAccess.Mentor).Lines, Is.Empty);
        Assert.That(_store.Read(_lead, false, _id, default, 0, history: true, mentor: true, access: MentorAccess.Lead).Lines, Is.Not.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void InvitedLeadMayReplyWithoutEarningOrConfirmingAnAnswer(bool discord)
    {
        const long day = 86400;
        AhelpStore.Result Reply(long at, MentorAccess access = MentorAccess.Lead) =>
            _store.Send(_id, _author, "Player", _lead, "Lead", false, false, "Help", Guid.NewGuid().ToString(),
                at, mentor: true, access: access, discord: discord);
        var claim = Act(_helper, AhelpAction.Claim).Event!.Ticket;
        Assert.That(Reply(11).Error, Is.EqualTo("forbidden"));
        var invited = Act(_author, AhelpAction.Escalate).Event!.Ticket;
        Assert.That(Act(_helper, AhelpAction.Escalate).Applied, Is.False);
        Assert.That(AhelpSystem.CanType(invited, _lead, false, false, MentorAccess.Lead), Is.True);
        Assert.That(AhelpSystem.CanType(claim, _lead, false, false, MentorAccess.Lead), Is.False);
        Assert.That(Reply(12, MentorAccess.Mentor).Error, Is.EqualTo("forbidden"));
        var leadReply = Reply(13).Event!.Ticket;
        Assert.That(leadReply.Assignee, Is.EqualTo(_helper));
        Assert.That(leadReply.Answered, Is.False);
        Assert.That(Act(_author, AhelpAction.Accept, claim.Assignment).Applied, Is.False);
        Assert.That(_store.Send(_id, _author, "Player", _helper, "Helper", false, false, "Answer", "answer",
            14, mentor: true, access: MentorAccess.Mentor).Applied, Is.True);
        Assert.That(_store.MarkMentorReviews(day + 14), Has.Length.EqualTo(1));
        var latest = Reply(day + 15).Event!;
        Assert.That(latest.Ticket.Answered, Is.True);
        Assert.That(latest.Ticket.ReviewReply, Is.Zero);
        Assert.That(_store.MarkMentorReviews(2 * day + 14), Is.Empty);
        Assert.That(_store.MarkMentorReviews(2 * day + 15).Single().Event!.Ticket.ReviewReply, Is.EqualTo(latest.Id));
        Assert.That(Act(_helper, AhelpAction.Release, claim.Assignment).Applied, Is.True);
        var afterRelease = Reply(2 * day + 16);
        // Only F1 exposes the legacy unassigned conversation to the lead.
        Assert.That(afterRelease.Applied, Is.EqualTo(!discord));
        if (!discord)
        {
            Assert.That(afterRelease.Claimed, Is.True);
            Assert.That(Act(_lead, AhelpAction.Release, afterRelease.Event!.Ticket.Assignment).Applied, Is.True);
        }
        var next = Act(Guid.NewGuid(), AhelpAction.Claim).Event!.Ticket;
        Assert.That(next.Escalated, Is.True);
        Assert.That(Reply(2 * day + 17).Applied, Is.True);
        Assert.That(Act(_lead, AhelpAction.ReviewPay, claim.Assignment, "stale").Applied, Is.False);
        Assert.That(_store.Rewards(), Is.Empty);
    }

    [Test]
    public void HostCanCloseWithoutPayOrInvitation()
    {
        var claim = Act(_helper, AhelpAction.Claim).Event!.Ticket;
        var close = _store.MentorChange(_id, _lead, "Host", MentorAccess.Host, AhelpAction.Resolve,
            "reason", "host-close", 12, claim.Assignment);
        Assert.That(close.Event!.Ticket.Status, Is.EqualTo(AhelpStatus.Closed));
        Assert.That(_store.Rewards(), Is.Empty);
    }

    [TestCase(MentorAccess.Host, true)]
    [TestCase(MentorAccess.Lead, false)]
    [TestCase(MentorAccess.None, false)]
    public void UninvitedHostApprovalRequiresCurrentHostAtCompletion(MentorAccess finalAccess, bool paid)
    {
        Assert.That(_store.Reserve(_id), Is.True);
        var claim = Act(_helper, AhelpAction.Claim).Event!.Ticket;
        AhelpStore.Result Pay(Guid who, long assignment, string reason) =>
            _store.MentorChange(_id, who, "Host", MentorAccess.Host, AhelpAction.ReviewPay, reason,
                Guid.NewGuid().ToString(), 12, assignment, discord: true, recipient: _helper);
        Answer(_helper);
        Assert.That(claim.CanReplyAsMentor(_lead, MentorAccess.Host), Is.False);
        Assert.That(Pay(_author, claim.Assignment, "own ticket").Applied, Is.False);
        Assert.That(Pay(_helper, claim.Assignment, "self").Applied, Is.False);
        Assert.That(Pay(_lead, claim.Assignment - 1, "stale").Applied, Is.False);
        Assert.That(Pay(_lead, claim.Assignment, "").Error, Is.EqualTo("reason_required"));
        var closing = Pay(_lead, claim.Assignment, "approved").Event!;
        Assert.That(closing.Ticket.Escalated, Is.False);
        Assert.That(_store.Rewards(), Is.Empty);
        var completed = _store.Complete(_id, 13, closing.Id, finalAccess);
        Assert.That(completed.Event!.Kind, Is.EqualTo(paid ? "finished" : "review_cancelled"));
        Assert.That(_store.Complete(_id, 14, closing.Id, finalAccess).Applied, Is.False);
        Assert.That(_store.Rewards().Length, Is.EqualTo(paid ? 1 : 0));
        if (paid)
            Assert.That(_store.Rewards().Single().Ticket.Assignee, Is.EqualTo(_helper));
    }

    [Test]
    public void ImmediateApprovalNeedsInvitationAndAnActualAnswer()
    {
        var assignment = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Assert.That(Act(_lead, AhelpAction.ReviewPay, assignment, "reason").Applied, Is.False);
        Act(_helper, AhelpAction.Escalate);
        Assert.That(Act(_lead, AhelpAction.ReviewPay, assignment, "reason").Error, Is.EqualTo("recipient_unavailable"));
        Answer(_helper);
        Assert.That(Act(_lead, AhelpAction.ReviewPay, assignment).Error, Is.EqualTo("reason_required"));
        foreach (var actor in new[] { _author, _helper })
            Assert.That(_store.MentorChange(_id, actor, "Lead", MentorAccess.Lead, AhelpAction.ReviewPay,
                "reason", Guid.NewGuid().ToString(), 11, assignment).Applied, Is.False);
        Assert.That(Act(_lead, AhelpAction.ReviewPay, assignment, "reason").Applied, Is.True);
        Assert.That(Act(_lead, AhelpAction.ReviewPay, assignment, "reason").Applied, Is.False);
        Assert.That(_store.Rewards().Single().Ticket.Assignee, Is.EqualTo(_helper));
    }

    [Test]
    public void ReviewAloneDoesNotAuthorizePayment()
    {
        var assignment = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Answer(_helper);
        var review = _store.MarkMentorReviews(86410).Single().Event!.Ticket.ReviewReply;
        Assert.That(_store.MentorChange(_id, _lead, "Lead", MentorAccess.Lead, AhelpAction.ReviewPay,
            "reason", "lead-pay", 86410, assignment, reviewReply: review, recipient: _helper).Error, Is.EqualTo("invitation_required"));
        Assert.That(Act(_author, AhelpAction.Accept, assignment).Applied, Is.True);
        Assert.That(_store.Rewards().Single().Ticket.Assignee, Is.EqualTo(_helper));
    }

    [Test]
    public void LeadCanInterveneButDoesNotPay()
    {
        var claim = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Assert.That(Act(_helper, AhelpAction.Escalate).Event!.Ticket.Escalated, Is.True);
        Assert.That(Act(_lead, AhelpAction.Suspend, claim, "reason").Applied, Is.True);
        Assert.That(Act(_helper, AhelpAction.Claim).Applied, Is.False);
        Assert.That(Act(_lead, AhelpAction.Resolve).Applied, Is.False);
        Assert.That(Act(_lead, AhelpAction.Resolve, text: "resolved").Applied, Is.True);
        Assert.That(_store.Rewards(), Is.Empty);
    }

    [Test]
    public void ForwardRequiresAuthorAndKeepsAdminConversationSeparate()
    {
        Assert.That(_store.Forward(_id, _helper, "Helper", "forward1", 4, 1).Applied, Is.False);
        var admin = _store.Forward(_id, _author, "Author", "forward2", 5, 1).Event!.Ticket;
        Assert.That(admin.Mentor, Is.False);
        Assert.That(_store.Forward(_id, _author, "Author", "forward3", 6, 1).Applied, Is.False);
        Assert.That(_store.Read(_author, false, admin.Id, default, 0).Lines.Last().Text, Is.EqualTo("help"));
        Assert.That(_store.Get(_id)!.Status, Is.EqualTo(AhelpStatus.New));
    }

    [Test]
    public void ReviewUsesTheLatestMessageFromEitherPlatformAndClearsOnReassignment()
    {
        const long day = 86400;
        var assignment = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Assert.That(_store.MarkMentorReviews(day + 9), Is.Empty);
        var answer = Answer(_helper).Event!;
        Assert.That(_store.MarkMentorReviews(day + 8), Is.Empty);
        Assert.That(_store.MarkMentorReviews(day + 9).Single().Event!.Ticket.ReviewReply, Is.EqualTo(answer.Id));
        Assert.That(_store.MarkMentorReviews(day + 10), Is.Empty);

        var followUp = _store.Send(_id, _author, "Player", _author, "Player", false, false,
            "still need help", "discord:player:reply", day + 11, mentor: true, discord: true);
        Assert.That(followUp.Event!.Ticket.ReviewReply, Is.Zero);
        Assert.That(_store.MarkMentorReviews(day * 2 + 11), Is.Empty);
        Assert.That(_store.MentorChange(_id, _lead, "Lead", MentorAccess.Lead, AhelpAction.ReviewPay, "old button",
            "stale-review", day * 2 + 11, assignment, reviewReply: answer.Id).Error, Is.EqualTo("review_changed"));

        var second = _store.Send(_id, _author, "Player", _helper, "Helper", false, false,
            "follow-up answer", "discord:helper:reply", day + 12, mentor: true, access: MentorAccess.Mentor, discord: true).Event!;
        Assert.That(_store.MarkMentorReviews(day * 2 + 11), Is.Empty);
        Assert.That(_store.MarkMentorReviews(day * 2 + 12).Single().Event!.Ticket.ReviewReply, Is.EqualTo(second.Id));
        Assert.That(_store.MentorChange(_id, _lead, "Lead", MentorAccess.Lead, AhelpAction.Reassign, "",
            "reassign-review", day * 2 + 13, assignment, replacement: _lead, replacementName: "Lead").Applied, Is.True);
        Assert.That(_store.MarkMentorReviews(day * 3), Is.Empty);
        Assert.That(_store.Get(_id)!.ReviewReply, Is.Zero);
    }

    [TestCase(AhelpAction.ReviewPay, false)]
    [TestCase(AhelpAction.ReviewPay, true)]
    [TestCase(AhelpAction.ReviewClose, true)]
    public void DiscordReplyFoundDuringReviewClosureReturnsTicketToWork(AhelpAction action, bool reviewed)
    {
        const long now = 86410;
        Assert.That(_store.Reserve(_id), Is.True);
        var assignment = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Answer(_helper);
        Assert.That(Act(_helper, AhelpAction.Escalate).Applied, Is.True);
        var review = reviewed ? _store.MarkMentorReviews(now).Single().Event!.Ticket.ReviewReply : 0;
        var closing = _store.MentorChange(_id, _lead, "Lead", MentorAccess.Lead, action, "Reviewed transcript",
            "review-close", now, assignment, reviewReply: review, recipient: action == AhelpAction.ReviewPay ? _helper : default).Event!;
        Assert.That(closing.Ticket.Status, Is.EqualTo(AhelpStatus.Closing));
        Assert.That(_store.Rewards(), Is.Empty);
        Assert.That(_store.Send(_id, _author, "Player", _author, "Player", false, false,
            "reply before channel freeze", "discord:player:late", now + 1, drain: true, mentor: true, discord: true).Applied, Is.True);
        Assert.That(_store.Complete(_id, now + 2, closing.Id, MentorAccess.Lead).Event!.Kind, Is.EqualTo("review_cancelled"));
        Assert.That(_store.Get(_id)!.Status, Is.EqualTo(AhelpStatus.Claimed));
        Assert.That(_store.MarkMentorReviews(now + 3), Is.Empty);
        Assert.That(_store.Rewards(), Is.Empty);
        var accepted = Act(_author, AhelpAction.Accept, assignment);
        Assert.That(accepted.Applied, Is.True);
        Assert.That(_store.Complete(_id, now + 3, closing.Id).Applied, Is.False);
        _store.Complete(_id, now + 4, accepted.Event!.Id);
        Assert.That(_store.Rewards().Single().Line.Author, Is.EqualTo(_author));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ImmediatePaymentRechecksSuspensionAndRolesAtCompletion(bool suspend)
    {
        _store.Reserve(_id);
        var assignment = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Act(_author, AhelpAction.Escalate);
        Answer(_helper);
        var closing = Act(_lead, AhelpAction.ReviewPay, assignment, "approved").Event!;
        Assert.That(_store.PendingMentorPayment(_id)!.Id, Is.EqualTo(closing.Id));
        if (suspend)
        {
            var player = Guid.NewGuid();
            var other = _store.Send(default, player, "Other", player, "Other", false, false, "help",
                "other", 12, mentor: true).Event!.Ticket.Id;
            var claim = _store.MentorChange(other, _helper, "Helper", MentorAccess.Mentor,
                AhelpAction.Claim, "", "other-claim", 13).Event!.Ticket.Assignment;
            Assert.That(_store.MentorChange(other, _lead, "Lead", MentorAccess.Lead,
                AhelpAction.Suspend, "suspended", "suspend", 14, claim).Applied, Is.True);
        }
        var result = _store.Complete(_id, 15, closing.Id, suspend ? MentorAccess.Lead : MentorAccess.None);
        Assert.That(result.Event!.Kind, Is.EqualTo("review_cancelled"));
        Assert.That(_store.Get(_id)!.Status, Is.EqualTo(AhelpStatus.Claimed));
        Assert.That(_store.PendingMentorPayment(_id), Is.Null);
        Assert.That(_store.Rewards(), Is.Empty);
        if (suspend) return;
        var retry = Act(_lead, AhelpAction.ReviewPay, assignment, "approved again").Event!;
        Assert.That(_store.Complete(_id, 16, closing.Id).Applied, Is.False);
        Assert.That(_store.Complete(_id, 16, retry.Id, MentorAccess.Lead).Applied, Is.True);
        Assert.That(_store.Rewards().Single().Ticket.Assignee, Is.EqualTo(_helper));
    }

    [TestCase(AhelpAction.ReviewPay, AhelpStatus.Resolved, 1)]
    [TestCase(AhelpAction.ReviewClose, AhelpStatus.Closed, 0)]
    public async Task OnlyAnotherLeadCanConcludeReviewAndConcurrentClicksPayAtMostOnce(
        AhelpAction action, AhelpStatus outcome, int rewards)
    {
        const long now = 86410;
        var assignment = Act(_helper, AhelpAction.Claim).Event!.Ticket.Assignment;
        Answer(_helper);
        Assert.That(Act(_helper, AhelpAction.Escalate).Applied, Is.True);
        var review = _store.MarkMentorReviews(now).Single().Event!.Ticket.ReviewReply;
        AhelpStore.Result Finish(Guid actor, MentorAccess access, string reason = "Reviewed transcript")
            => _store.MentorChange(_id, actor, "Reviewer", access, action, reason, Guid.NewGuid().ToString(),
                now, assignment, reviewReply: review, recipient: action == AhelpAction.ReviewPay ? _helper : default);
        Assert.That(Finish(_author, MentorAccess.Lead).Error, Is.EqualTo("self_approval"));
        Assert.That(Finish(_helper, MentorAccess.Lead).Error, Is.EqualTo("self_approval"));
        Assert.That(Finish(Guid.NewGuid(), MentorAccess.Mentor).Error, Is.EqualTo("not_lead"));
        Assert.That(Finish(_lead, MentorAccess.Lead, "").Error, Is.EqualTo("reason_required"));
        var results = await Task.WhenAll(Task.Run(() => Finish(_lead, MentorAccess.Lead)),
            Task.Run(() => Finish(_lead, MentorAccess.Lead)));
        Assert.That(results.Count(result => result.Applied), Is.EqualTo(1));
        Assert.That(_store.Get(_id)!.Status, Is.EqualTo(outcome));
        Assert.That(Act(_author, AhelpAction.Accept, assignment).Applied, Is.False);
        var payouts = _store.Rewards();
        Assert.That(payouts, Has.Length.EqualTo(rewards));
        if (rewards == 1)
        {
            Assert.That(payouts.Single().Ticket.Assignee, Is.EqualTo(_helper));
            Assert.That(payouts.Single().Line.Author, Is.EqualTo(_lead));
        }
    }

    [Test]
    public void RoundAndRestartPreserveAssignmentAndDiscordDelivery()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mentor-{Guid.NewGuid()}.sqlite3");
        try
        {
            _store.Dispose();
            using (var first = AhelpStore.OpenForServer(path, 1))
            {
                _store = first;
                _id = first.Send(default, _author, "Player", _author, "Player", false, false, "q", "q", 2, mentor: true).Event!.Ticket.Id;
                first.SetMentorOffDuty(_lead, true, 2);
                first.Ack(first.Pending(3).Single().Id, true, 0);
                Assert.That(first.Reserve(_id), Is.True);
                Act(_helper, AhelpAction.Claim);
                Answer(_helper);
                Assert.That(first.CloseOpenTickets("round", 12), Is.Empty);
            }
            _store = AhelpStore.OpenForServer(path, 13);
            Assert.That(_store.MentorOffDuty(_lead), Is.True);
            Assert.That(_store.Pending(14).Single().Kind, Is.EqualTo("claimed"));
            var ticket = _store.Get(_id)!;
            Assert.That(ticket.Answered, Is.True);
            Assert.That(Act(_author, AhelpAction.Accept, ticket.Assignment).Applied, Is.True);
            _store.ResetRound("next", 16);
            Assert.That(_store.Rewards(), Is.Empty);
            _store.Complete(_id, 17);
            Assert.That(_store.Rewards().Single().Ticket.Assignee, Is.EqualTo(_helper));
        }
        finally
        {
            _store.Dispose();
            File.Delete(path);
            File.Delete(path + "-shm");
            File.Delete(path + "-wal");
        }
    }
}
