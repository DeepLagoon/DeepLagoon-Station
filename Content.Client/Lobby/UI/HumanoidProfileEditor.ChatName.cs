using Content.Client.Chat;
using Content.Client.UserInterface.Systems.Chat;
using Content.Client.UserInterface.Systems.Chat.Controls;
using Content.Shared._DeepLagoon.DiscordLink;
using Content.Shared._DeepLagoon.Speech;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.Lobby.UI;

public sealed partial class HumanoidProfileEditor
{
    private BoxContainer? _nameControls;
    private Label? _nameLocked;
    private Label? _namePreview;
    private Button? _nameAuto;
    private ChatColorWheel? _nameWheel;
    private ColorSelectorSliders? _nameRgb;
    private bool _syncingName;

    private bool CanCustomizeChatName() =>
        _entManager.System<SharedDiscordBoostSystem>().CanCustomizeChatName(_playerManager.LocalSession);

    private Color PreviewNameColor(SpeechBarkSettings settings)
    {
        if (CanCustomizeChatName() && SpeechBarkSettings.IsNameColor(settings.ChatNameColor))
            return Color.FromHex(settings.ChatNameColor);

        var chat = UserInterfaceManager.GetUIController<ChatUIController>();
        return Color.FromHex(chat.GetNameColor(Profile?.Name ?? ""));
    }

    private bool ChangeChatNameColor(string value)
    {
        if (Profile == null || !CanCustomizeChatName() ||
            value.Length != 0 && !SpeechBarkSettings.IsNameColor(value))
            return false;

        Profile = Profile.WithSpeechBarks(Profile.SpeechBarks with { ChatNameColor = value });
        UpdateChatNameControls(Profile.SpeechBarks);
        UpdateSpeechBubblePreview();
        SetDirty();
        return true;
    }

    private void AddChatNameControls(BoxContainer content)
    {
        _nameLocked = new Label { Text = Loc.GetString("speech-name-supporter") };
        content.AddChild(_nameLocked);
        _nameControls = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 4 };
        content.AddChild(_nameControls);
        var row = new BoxContainer { SeparationOverride = 8 };
        row.AddChild(new Label { Text = Loc.GetString("speech-name-color") });
        _nameAuto = new Button { Text = Loc.GetString("speech-name-auto") };
        _nameAuto.OnPressed += _ => ChangeChatNameColor("");
        row.AddChild(_nameAuto);
        _nameControls.AddChild(row);

        var picker = new BoxContainer { SeparationOverride = 8 };
        _nameWheel = new ChatColorWheel { SetWidth = 150 };
        _nameRgb = new ColorSelectorSliders { IsAlphaVisible = false, HorizontalExpand = true };
        _nameWheel.OnColorChanged += Select;
        _nameRgb.OnColorChanged += Select;
        picker.AddChild(_nameWheel);
        picker.AddChild(_nameRgb);
        _nameControls.AddChild(picker);
        var example = new BoxContainer { SeparationOverride = 4 };
        _namePreview = new Label();
        example.AddChild(_namePreview);
        example.AddChild(new Label { Text = Loc.GetString("speech-name-example") });
        _nameControls.AddChild(example);

        void Select(Color color)
        {
            if (!_syncingName)
                ChangeChatNameColor(color.ToHexNoAlpha());
        }
    }

    private void UpdateChatNameControls(SpeechBarkSettings settings)
    {
        if (_nameControls == null)
            return;

        _nameLocked!.Visible = !(_nameControls.Visible = CanCustomizeChatName());
        if (!_nameControls.Visible)
            return;

        _syncingName = true;
        try
        {
            var color = PreviewNameColor(settings);
            _nameAuto!.Disabled = settings.ChatNameColor.Length == 0;
            _nameWheel!.SelectedColor = color;
            _nameRgb!.Color = color;
            _namePreview!.Text = Profile?.Name ?? "";
            _namePreview.FontColorOverride = ChatNameMarkup.Readable(color, ChatNameMarkup.DefaultBackground);
        }
        finally
        {
            _syncingName = false;
        }
    }
}
