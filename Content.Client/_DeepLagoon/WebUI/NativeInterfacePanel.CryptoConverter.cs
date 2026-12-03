namespace Content.Client._DeepLagoon.WebUI;

public sealed partial class NativeInterfacePanel
{
    private void CryptoConverter()
    {
        var labels = _data.Object("labels");
        var heading = new Robust.Client.UserInterface.Controls.Label
        {
            Text = labels.String("title"),
            FontColorOverride = Robust.Shared.Maths.Color.FromHex(_data.String("accent")),
        };
        _body.AddChild(heading);
        Text(_body, labels.String(_data.Bool("powered") ? "online" : "offline"));
        Text(_body, labels.String("wallet") + ": " + (_data.Bool("bound") ? _data.String("address") : labels.String("unbound")));
        if (_data.Bool("bound"))
        {
            Text(_body, labels.String("balance") + ": " + _data.String("balance") + " " + _data.String("asset"));
            Text(_body, labels.String("remaining") + ": " + _data.Int("remaining") + " " + labels.String("seconds"));
        }
        Text(_body, labels.String("spot") + ": " + _data.String("spot"));
        Text(_body, labels.String("average") + ": " + _data.String("average"));
        Text(_body, labels.String("rate") + ": " + _data.Int("rate") + " " + _data.String("reward") + "/" + labels.String("hour"));
        Text(_body, labels.String("level") + ": " + _data.Int("level"));
        Text(_body, labels.String("threshold") + ": " + _data.String("threshold"));
        Text(_body, labels.String("hold") + ": " + _data.Int("hold") + " " + labels.String("seconds"));
        Text(_body, labels.String("cost") + ": " + _data.Int("coins") + " " + _data.String("asset") + " → 1 " + _data.String("reward"));
        Text(_body, labels.String("produced") + ": " + _data.Int("produced"));
        Text(_body, _data.String("status"));
        var control = !_data.Bool("busy") && (!_data.Bool("bound") || _data.Bool("canControl"));
        Button(_body, labels.String("bind"), () => Send("bind"), control && _data.Bool("powered"));
        Button(_body, labels.String("stop"), () => Send("stop"), control && _data.Bool("bound"));
        Button(_body, labels.String("refresh"), () => Send("refresh"), !_data.Bool("busy"));
    }
}
