namespace Content.Client._DeepLagoon.WebUI;

public sealed partial class NativeInterfacePanel
{
    private void CryptoConverter()
    {
        var labels = _data.Object("labels");
        Text(_body, labels.String("title"));
        Text(_body, labels.String(_data.Bool("powered") ? "online" : "offline"));
        Text(_body, labels.String("wallet") + ": " + (_data.Bool("bound") ? _data.String("address") : labels.String("unbound")));
        if (_data.Bool("bound"))
        {
            Text(_body, labels.String("balance") + ": " + _data.String("balance") + " GOI");
            Text(_body, labels.String("remaining") + ": " + _data.Int("remaining") + " s");
        }
        Text(_body, labels.String("spot") + ": " + _data.String("spot"));
        Text(_body, labels.String("average") + ": " + _data.String("average"));
        Text(_body, labels.String("chance") + ": " + _data.String("chance"));
        Text(_body, labels.String("cost") + ": " + _data.Int("coins") + " GOI → 1 TC");
        Text(_body, labels.String("produced") + ": " + _data.Int("produced"));
        Text(_body, _data.String("status"));
        var control = !_data.Bool("busy") && (!_data.Bool("bound") || _data.Bool("canControl"));
        Button(_body, labels.String("bind"), () => Send("bind"), control && _data.Bool("powered"));
        Button(_body, labels.String("stop"), () => Send("stop"), control && _data.Bool("bound"));
        Button(_body, labels.String("refresh"), () => Send("refresh"), !_data.Bool("busy"));
    }
}
