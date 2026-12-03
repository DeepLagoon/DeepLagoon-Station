using System.Linq;
using System.Numerics;
using Content.Client._DeepLagoon.WebUI;
using Content.Client.UserInterface.Controls;
using Content.Shared._DeepLagoon.PersonalStorage;
using Robust.Client.UserInterface;

namespace Content.Client._DeepLagoon.PersonalStorage;

public sealed class PersonalStorageWindow : FancyWindow
{
    public readonly TguiPanel Panel = new(inheritChatAppearance: false);
    public PersonalStorageWindow()
    {
        Title = Loc.GetString("dl-storage-title"); MinSize = new Vector2(360, 260); SetSize = new Vector2(650, 620);
        ContentsContainer.AddChild(Panel);
    }
}

public sealed class PersonalStorageTerminalBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PersonalStorageWindow? _window;
    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<PersonalStorageWindow>();
        _window.Panel.OnClose += Close;
        _window.Panel.OnAction += Action;
        SendMessage(new PersonalStorageAction("refresh"));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is not PersonalStorageUpdate state || _window == null) return;
        var labels = new TguiData();
        foreach (var key in new[] { "title", "description", "deposit-help", "capacity", "expand", "withdraw", "refresh", "empty", "previous", "next", "working" })
            labels.String(key, Loc.GetString("dl-storage-" + key));
        var data = new TguiData().Object("labels", labels).Bool("available", state.Available).Bool("busy", state.Busy)
            .Number("capacity", state.Capacity).Number("count", state.Count).Number("page", state.Page).Number("pages", state.Pages)
            .String("expandToken", state.ExpandToken.ToString()).String("message", state.Message.Length == 0 ? "" : Loc.GetString(state.Message))
            .Array("items", state.Items.Select(item => new TguiData().String("id", item.Id.ToString())
                .String("name", item.Name).Number("quantity", item.Quantity).Bool("busy", item.Busy)));
        _window.Panel.SetState("PersonalStorage", data.ToString(), Loc.GetString("dl-storage-title"));
    }

    private void Action(string action, string payload)
    {
        if (!TguiActionData.TryParse(payload, out var data) || data == null) return;
        if (action == "refresh") { data.TryInt("page", out var page); SendMessage(new PersonalStorageAction(action, page: page)); }
        else if (action == "expand" && Guid.TryParse(data.String("token"), out var token)) SendMessage(new PersonalStorageAction(action, token));
        else if (action == "withdraw" && Guid.TryParse(data.String("id"), out var item))
            SendMessage(new PersonalStorageAction(action, Guid.NewGuid(), item));
    }
}
