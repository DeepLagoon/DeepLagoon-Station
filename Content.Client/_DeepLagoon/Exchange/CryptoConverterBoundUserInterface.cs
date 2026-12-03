using System.Numerics;
using Content.Client._DeepLagoon.WebUI;
using Content.Client.UserInterface.Controls;
using Content.Shared._DeepLagoon.Exchange;
using Robust.Client.UserInterface;

namespace Content.Client._DeepLagoon.Exchange;

public sealed class CryptoConverterWindow : FancyWindow
{
    public readonly TguiPanel Panel = new(inheritChatAppearance: false);
    public CryptoConverterWindow()
    {
        Title = Loc.GetString("dl-converter-title");
        MinSize = new Vector2(360, 300); SetSize = new Vector2(520, 650);
        ContentsContainer.AddChild(Panel);
    }
}

public sealed class CryptoConverterBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private CryptoConverterWindow? _window;
    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<CryptoConverterWindow>();
        _window.Panel.OnClose += Close;
        _window.Panel.OnAction += (action, _) =>
        {
            if (action is "bind" or "stop" or "refresh") SendMessage(new CryptoConverterAction(action));
        };
        SendMessage(new CryptoConverterAction("refresh"));
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is not CryptoConverterUpdate state || _window == null) return;
        var labels = new TguiData();
        foreach (var key in new[] { "title", "wallet", "balance", "spot", "average", "chance", "rate", "level", "threshold", "hold", "remaining", "cost", "produced", "bind", "stop", "refresh", "online", "offline", "unbound", "hour", "seconds", "minutes" })
            labels.String(key, Loc.GetString("dl-converter-" + key));
        var data = new TguiData().Object("labels", labels)
            .Bool("bound", state.Bound).Bool("powered", state.Powered).Bool("busy", state.Busy).Bool("canControl", state.CanControl)
            .String("address", state.Address).String("balance", state.Balance).String("spot", state.Spot)
            .String("average", state.Average).String("chance", state.Chance)
            .String("asset", state.Asset).String("reward", state.Reward).String("accent", state.Accent).String("threshold", state.NextThreshold)
            .Number("rate", state.HourlyRate).Number("level", state.Level).Number("hold", state.HoldRemaining)
            .String("status", state.Status.Length == 0 ? "" : Loc.GetString("dl-converter-status-" + state.Status))
            .Number("remaining", state.Remaining).Number("coins", state.Coins).Number("produced", state.Produced);
        _window.Panel.SetState("CryptoConverter", data.ToString(), Loc.GetString("dl-converter-title"));
    }
}
