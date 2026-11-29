using System.Linq;

namespace Content.Client._DeepLagoon.WebUI;

public sealed partial class NativeInterfacePanel
{
    private void PersonalStorage()
    {
        var labels = _data.Object("labels");
        Text(_body, labels.String("description"));
        Text(_body, labels.String("deposit-help"));
        Text(_body, labels.String("capacity") + ": " + _data.Int("count") + " / " + _data.Int("capacity"));
        Text(_body, _data.String("message"));
        var enabled = _data.Bool("available") && !_data.Bool("busy");
        var token = _data.String("expandToken");
        Button(_body, labels.String("expand"), () => Send("expand", new TguiData().String("token", token)), enabled);
        Button(_body, labels.String("refresh"), () => Send("refresh"));
        var items = _data.Array("items").ToList();
        if (items.Count == 0) Text(_body, labels.String("empty"));
        foreach (var item in items)
        {
            var row = Row(); _body.AddChild(row);
            Text(row, item.String("name") + " × " + item.Int("quantity"));
            Button(row, labels.String("withdraw"), () => Send("withdraw", new TguiData().String("id", item.String("id"))), enabled && !item.Bool("busy"));
        }
        var paging = Row(); _body.AddChild(paging);
        var page = _data.Int("page");
        Button(paging, labels.String("previous"), () => Send("refresh", new TguiData().Number("page", page - 1)), page > 0);
        Text(paging, (page + 1) + " / " + _data.Int("pages"));
        Button(paging, labels.String("next"), () => Send("refresh", new TguiData().Number("page", page + 1)), page + 1 < _data.Int("pages"));
    }
}
