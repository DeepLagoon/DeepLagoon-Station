using System.Numerics;
using Content.Client._DeepLagoon.WebUI;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client.Shuttles.UI;

public sealed partial class NavScreen
{
    public DefaultWindow OpenPilotSettings()
    {
        var popup = new DefaultWindow { Title = "Настройки пилотирования", MinSize = new Vector2(360, 240) };
        var body = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 8 };
        Add("Поиск IFF: название / компания", "search", IffSearchCriteria.Text);
        Add("Дальность IFF, м", "range", NavRadar.MaximumIFFDistance.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("Предел скорости, м/с", "speed", MaximumShuttleSpeedValue.Text);
        var close = new Button { Text = "Закрыть" };
        close.OnPressed += _ => popup.Close();
        body.AddChild(close);
        popup.Contents.AddChild(body);
        popup.OnClose += () => popup.Dispose();
        popup.OpenCentered();
        return popup;

        void Add(string label, string id, string value)
        {
            body.AddChild(new Label { Text = label });
            var edit = new LineEdit { Text = value };
            edit.OnTextEntered += args => Apply(args.Text);
            edit.OnFocusExit += args => Apply(args.Text);
            body.AddChild(edit);
            void Apply(string text)
            {
                if (TguiActionData.TryParse(new TguiData().String("id", id).String("value", text).ToString(), out var args)) TguiAction(args!);
            }
        }
    }
}
