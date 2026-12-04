using Content.Shared._DeepLagoon.Medical;
using Robust.Client.Audio;
using Robust.Client.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Player;

namespace Content.Client._DeepLagoon.Medical;

public sealed class DeepLagoonHearingTraumaSystem : EntitySystem
{
    [Dependency] private IAudioManager _audio = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    private EntityUid? _affected;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DeepLagoonHearingTraumaComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<DeepLagoonHearingTraumaComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<DeepLagoonHearingTraumaComponent, LocalPlayerAttachedEvent>(OnAttached);
        SubscribeLocalEvent<DeepLagoonHearingTraumaComponent, LocalPlayerDetachedEvent>(OnDetached);
        _cfg.OnValueChanged(CVars.AudioMasterVolume, OnVolumeChanged);
    }

    public override void Shutdown()
    {
        _cfg.UnsubValueChanged(CVars.AudioMasterVolume, OnVolumeChanged);
        Restore();
        base.Shutdown();
    }

    private void OnStartup(EntityUid uid, DeepLagoonHearingTraumaComponent comp, ComponentStartup args) => Apply(uid);
    private void OnAttached(EntityUid uid, DeepLagoonHearingTraumaComponent comp, LocalPlayerAttachedEvent args) => Apply(uid);
    private void OnShutdown(EntityUid uid, DeepLagoonHearingTraumaComponent comp, ComponentShutdown args) { if (_affected == uid) Restore(); }
    private void OnDetached(EntityUid uid, DeepLagoonHearingTraumaComponent comp, LocalPlayerDetachedEvent args) { if (_affected == uid) Restore(); }

    private void Apply(EntityUid uid)
    {
        if (_player.LocalEntity != uid)
            return;
        _affected = uid;
        OnVolumeChanged(_cfg.GetCVar(CVars.AudioMasterVolume));
    }

    private void OnVolumeChanged(float volume)
    {
        if (_affected != null)
            _audio.SetMasterGain(volume * 0.15f);
    }

    private void Restore()
    {
        if (_affected == null)
            return;
        _affected = null;
        _audio.SetMasterGain(_cfg.GetCVar(CVars.AudioMasterVolume));
    }
}
