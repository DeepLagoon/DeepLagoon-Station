using Content.Shared._DeepLagoon.Ahelp;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._DeepLagoon.Ahelp;

public sealed partial class AhelpWindow
{
    private readonly BoxContainer _mentorRows = new() { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 4 };
    private readonly ScrollContainer _mentorScroll = new() { Visible = false, MaxHeight = 145, HScrollEnabled = false };
    private MentorPanel? _mentorDetails;
    private AhelpAction? _mentorView;
    private Guid _reasonRecipient;

    private void RenderMentorActions()
    {
        _mentorRows.DisposeAllChildren();
        _mentorScroll.Visible = false;
        if (_selected is not { Mentor: true } ticket) return;
        if (_access.IsLead() && _mentorDetails is { } panel)
        {
            _tabs.AddChild(Button("Смена ответственного", () => Toggle(AhelpAction.History)));
            if (_mentorView == AhelpAction.History)
            {
                if (panel.History.Length == 0) _mentorRows.AddChild(WrappedText("Назначений пока нет."));
                foreach (var change in panel.History)
                {
                    var date = DateTimeOffset.FromUnixTimeSeconds(change.At).ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
                    _mentorRows.AddChild(WrappedText($"{date} · {change.Description}"));
                }
                _mentorScroll.Visible = true;
            }
        }
        if (_historyMode || ticket.Status >= AhelpStatus.Closing) return;
        var author = ticket.Player == _actor;
        var mine = ticket.Assignee == _actor;
        var lead = _access.IsLead();
        if (author)
        {
            if (ticket.Forum && ticket.Assignee != null && _mentorDetails is { Recipients.Length: > 0 } responders)
            {
                _toolbar.AddChild(Button("Помогло", () => Toggle(AhelpAction.Accept)));
                if (_mentorView == AhelpAction.Accept)
                {
                    _mentorScroll.Visible = true;
                    foreach (var candidate in responders.Recipients)
                        _mentorRows.AddChild(Button($"Подтвердить помощь · {candidate.Name} · 1 LC",
                            () => Mutate(AhelpAction.Accept, recipient: candidate.Id)));
                }
            }
            else if (!ticket.Forum && ticket.Answered) Add(_toolbar, "Помогло · +1 LC ментору", AhelpAction.Accept);
            if (ticket.Assignee != null) Add(_toolbar, "Сменить ментора", AhelpAction.Release);
            Add(_toolbar, "Отменить обращение", AhelpAction.Close, confirm: true);
            Add(_playerActions, "Передать переписку в AHelp", AhelpAction.Forward, confirm: true);
        }
        else
        {
            if (!ticket.Excluded && ticket.Status == AhelpStatus.New) Add(_toolbar, "Взять", AhelpAction.Claim);
            if (ticket.Assignee != null && (mine || lead)) Add(_toolbar, "Вернуть в очередь", AhelpAction.Release);
            if (lead)
            {
                if (ticket.Forum) Ask("Снять запрет", AhelpAction.Reinstate, "Игровое имя | причина");
                Ask("Переназначить", AhelpAction.Reassign, ticket.Forum ? "Игровое имя | причина переназначения" : "Игровое имя нового ментора");
                if (!mine)
                {
                    if (_access.CanApprovePayment(ticket.Forum || ticket.Escalated) && _mentorDetails is { } choices)
                    {
                        _toolbar.AddChild(Button("Выплатить 1 LC…", () => Toggle(AhelpAction.ReviewPay), _operation != Guid.Empty));
                        if (_mentorView == AhelpAction.ReviewPay)
                        {
                            _mentorScroll.Visible = true;
                            if (choices.Recipients.Length == 0)
                                _mentorRows.AddChild(WrappedText("Нет доступных получателей. Можно завершить без LC."));
                            foreach (var candidate in choices.Recipients)
                                _mentorRows.AddChild(Button($"Завершить с выплатой 1 LC · {candidate.Name}", () =>
                                    Prompt(AhelpAction.ReviewPay, $"Причина выплаты 1 LC для {candidate.Name}", ticket.ReviewReply, candidate.Id)));
                        }
                    }
                    if (ticket.ReviewReply != 0)
                        Ask("Завершить без LC", AhelpAction.ReviewClose, "Причина завершения", ticket.ReviewReply);
                    else
                        Ask("Завершить без LC", AhelpAction.Resolve, "Причина завершения");
                    if (ticket.Assignee != null) Ask("Отстранить", AhelpAction.Suspend, "Причина отстранения ментора");
                }
            }
        }
        if (!ticket.Escalated && (author || mine))
            Add(_playerActions, "Позвать главного ментора", AhelpAction.Escalate);

        void Add(BoxContainer row, string label, AhelpAction action, bool confirm = false)
        {
            var button = new Button { Text = label, Disabled = _operation != Guid.Empty };
            button.OnPressed += _ =>
            {
                if (confirm && button.Text == label)
                {
                    button.Text = action != AhelpAction.Forward ? "Да, отменить" :
                        ticket.ForwardTarget > 0 ? $"Да, добавить копию в AHelp №{ticket.ForwardTarget}" : "Да, создать AHelp с копией";
                    return;
                }
                Mutate(action);
            };
            row.AddChild(button);
        }

        void Toggle(AhelpAction action)
        {
            _mentorView = _mentorView == action ? null : action;
            _reason.Visible = false;
            Render();
        }

        void Prompt(AhelpAction action, string prompt, long reviewReply, Guid recipient = default)
        {
            _reasonAction = action;
            _reasonReviewReply = reviewReply;
            _reasonRecipient = recipient;
            _reason.Clear();
            _reason.PlaceHolder = prompt + " · Enter для подтверждения";
            _reason.Visible = true;
            _reason.GrabKeyboardFocus();
        }

        void Ask(string label, AhelpAction action, string prompt, long reviewReply = 0)
        {
            _toolbar.AddChild(Button(label, () => Prompt(action, prompt, reviewReply), _operation != Guid.Empty));
        }
    }
}
