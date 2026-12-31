namespace Content.Client.Lobby.UI;

public sealed partial class HumanoidProfileEditor
{
    private bool SetAriralSprite(bool head, bool legacy)
    {
        if (Profile == null || Profile.Species != "Ariral")
            return false;

        var appearance = Profile.Appearance.Clone();
        if (head)
            appearance.LegacyAriralHead = legacy;
        else
            appearance.LegacyAriralBody = legacy;

        Profile = Profile.WithCharacterAppearance(appearance);
        _appearanceRedo = null;
        UpdateAriralControls();
        SetDirty();
        ReloadProfilePreview();
        return true;
    }

    private void UpdateAriralControls()
    {
        AriralHeadRow.Visible = AriralBodyRow.Visible = Profile?.Species == "Ariral";
        if (Profile == null || Profile.Species != "Ariral")
            return;

        AriralHeadChoice.SelectId(Profile.Appearance.LegacyAriralHead ? 0 : 1);
        AriralBodyChoice.SelectId(Profile.Appearance.LegacyAriralBody ? 0 : 1);
    }
}
