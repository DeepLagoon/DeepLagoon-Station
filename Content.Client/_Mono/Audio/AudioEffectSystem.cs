// some parts taken and modified from https://github.com/TornadoTechnology/finster/blob/1af5daf6270477a512ee9d515371311443e97878/Content.Shared/_Finster/Audio/SharedAudioEffectsSystem.cs#L13 , credit to docnite
// they're under WTFPL so its quite allowed

using Content.Shared.GameTicking;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Effects;
using Robust.Shared.Audio.Sources;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Timing;
using DependencyAttribute = Robust.Shared.IoC.DependencyAttribute;

namespace Content.Goobstation.Client.Audio;

public sealed partial class AudioEffectSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;

    // Один слот на помещение слушателя. У всех источников общий хвост реверберации.
    private EntityUid? _slot;
    private EntityUid? _effect;
    private readonly Dictionary<EntityUid, GameTick> _routed = new();
    private bool _unavailable;
    private ReverbProperties? _applied;

    public bool HasRoomEffect(EntityUid uid) => _routed.ContainsKey(uid);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(_ => Cleanup());
        SubscribeLocalEvent<AudioComponent, ComponentRemove>(OnRemove);
    }

    private void OnRemove(EntityUid uid, AudioComponent component, ComponentRemove args)
        => _routed.Remove(uid);

    public override void Shutdown()
    {
        Cleanup();
        base.Shutdown();
    }

    private void Cleanup()
    {
        DetachAll();
        if (TryComp<AudioAuxiliaryComponent>(_slot, out var slot))
            slot.Auxiliary?.Dispose();
        TryQueueDel(_slot);
        TryQueueDel(_effect);
        _slot = _effect = null;
        _applied = null;
    }

    internal void DetachAll()
    {
        foreach (var uid in _routed.Keys)
        {
            if (TryComp<AudioComponent>(uid, out var audio) && audio.Loaded && audio.Auxiliary == null)
                ((IAudioSource) audio).SetAuxiliary(null);
        }

        _routed.Clear();
    }

    internal bool TryUpdateRoom(in ReverbProperties room, out IAuxiliaryAudio? output)
    {
        output = null;
        if (_unavailable)
            return false;

        try
        {
            if (!TryComp<AudioAuxiliaryComponent>(_slot, out var slot) ||
                !TryComp<AudioEffectComponent>(_effect, out var effect))
            {
                Cleanup();
                (_slot, slot) = _audio.CreateAuxiliary();
                (_effect, effect) = _audio.CreateEffect();
            }

            if (_applied != room)
            {
                _audio.SetEffectPreset(_effect!.Value, effect, room);
                _audio.SetEffect(_slot!.Value, slot, _effect);
                _applied = room;
            }

            output = slot.Auxiliary;
            return true;
        }
        catch (Exception ex)
        {
            // В безголовом клиенте может не быть OpenAL EFX.
            _unavailable = true;
            Cleanup();
            Log.Warning($"Area echo unavailable: {ex.Message}");
            return false;
        }
    }

    internal void Route(EntityUid uid, IAudioSource source, EntityUid? networkSlot, IAuxiliaryAudio? output, GameTick modified = default)
    {
        if (networkSlot != null)
        {
            _routed.Remove(uid);
            return;
        }

        // SharedAudioSystem.SetAuxiliary помечает сетевой звук изменённым.
        // При откате предсказания это перематывает уже играющую музыку.
        if (output == null)
        {
            if (_routed.Remove(uid))
                source.SetAuxiliary(null);
            return;
        }

        // После сетевого обновления движок заново выставляет Auxiliary.
        if (_routed.TryGetValue(uid, out var previous) && previous == modified)
            return;

        source.SetAuxiliary(output);
        _routed[uid] = modified;
    }
}
