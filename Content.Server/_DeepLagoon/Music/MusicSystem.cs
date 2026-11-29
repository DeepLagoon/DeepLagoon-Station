using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Content.Server.Administration.Managers;
using Content.Shared._DeepLagoon.Music;
using Content.Shared.GameTicking;
using Content.Shared.Administration;
using Robust.Server.GameObjects;
using Robust.Shared.GameObjects.Components;
using Content.Shared.Toggleable;
using Robust.Shared.Configuration;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Server.Player;
using Robust.Shared.Player;

namespace Content.Server._DeepLagoon.Music;

public sealed class MusicSystem : EntitySystem
{
    [Dependency] private readonly MusicApi _api = default!;
    [Dependency] private readonly MusicBroadcastSystem _broadcast = default!;
    [Dependency] private readonly IConfigurationManager _cfg = default!;
    [Dependency] private readonly IAdminManager _admins = default!;
    [Dependency] private readonly UserInterfaceSystem _ui = default!;
    [Dependency] private readonly AppearanceSystem _appearance = default!;
    [Dependency] private readonly ILogManager _log = default!;
    [Dependency] private readonly INetManager _net = default!;
    private INetManager NetManager => _net;

    private ISawmill _sawmill = default!;

    private readonly Dictionary<string, MusicChannel> _channels = new();

    private readonly Dictionary<string, MusicTrack> _known = new();

    private CancellationTokenSource _lifetime = new();

    private float _defaultGain;

    public bool Enabled => _cfg.GetCVar(MusicCVars.Enabled);

    public event Action? StateChanged;

    public sealed class MusicChannel
    {
        public readonly string Name;
        public readonly List<MusicTrack> Queue = new();
        public readonly List<ICommonSession> Audience = new();
        public readonly HashSet<ICommonSession> Pending = new();

        public MusicTrack? Current;
        public byte[]? Frame;
        public MusicPlaybackStatus Status = MusicPlaybackStatus.Stopped;
        public float Position;
        public float Gain;
        public uint SourceNetEntity;
        public float MaxDistance = MusicConstants.SpeakerMaxDistance;
        public int RunId;
        public float StartAt;
        public float PublishTimer;

        public MusicChannel(string name, float gain)
        {
            Name = name;
            Gain = gain;
        }

        public bool IsGlobal => Name == MusicChannels.Global;
    }

    private MusicChannel Channel(string name) => Channel(name, _defaultGain);

    private MusicChannel Channel(string name, float gain)
    {
        if (_channels.TryGetValue(name, out var existing))
            return existing;

        var created = new MusicChannel(name, gain);
        _channels[name] = created;
        return created;
    }

    public MusicChannel? Find(string name) => _channels.GetValueOrDefault(name);

    public float DefaultGain => _defaultGain;

    private void Remember(IEnumerable<MusicTrack> tracks)
    {
        foreach (var track in tracks)
        {
            if (_known.Count >= MusicConstants.MaxResults * 4)
                _known.Clear();

            _known[track.Id] = track;
        }
    }

    private MusicTrack Describe(string id)
    {
        if (_known.TryGetValue(id, out var known))
            return known;

        return new MusicTrack(id, id, string.Empty, 0f);
    }

    public override void Initialize()
    {
        base.Initialize();
        _sawmill = _log.GetSawmill("dl.music");
        NetManager.RegisterNetMessage<MusicPlaybackNetMessage>();
        _defaultGain = MusicRules.ClampGain(_cfg.GetCVar(MusicCVars.GlobalGain));
        _cfg.OnValueChanged(MusicCVars.GlobalGain, value =>
        {
            _defaultGain = MusicRules.ClampGain(value);

            if (_channels.TryGetValue(MusicChannels.Global, out var global))
                global.Gain = _defaultGain;

            RefreshSpeakers();
            Publish();
        });

        SubscribeLocalEvent<MusicSpeakerComponent, MusicSearchRequestMessage>(OnSearch);
        SubscribeLocalEvent<MusicSpeakerComponent, MusicPlayRequestMessage>(OnPlay);
        SubscribeLocalEvent<MusicSpeakerComponent, MusicControlMessage>(OnControl);
        SubscribeLocalEvent<MusicSpeakerComponent, MusicSetGainMessage>(OnGain);
        SubscribeLocalEvent<MusicSpeakerComponent, MusicSetTimeMessage>(OnSetTime);
        SubscribeLocalEvent<MusicSpeakerComponent, BoundUIOpenedEvent>(OnOpened);
        SubscribeLocalEvent<MusicSpeakerComponent, ComponentShutdown>(OnSpeakerShutdown);

        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawned);
    }

    private static string ChannelFor(EntityUid speaker, IEntityManager entities) =>
        MusicChannels.Speaker((uint) entities.GetNetEntity(speaker).Id);

    public override void Shutdown()
    {
        base.Shutdown();
        _lifetime.Cancel();
        _lifetime.Dispose();

        foreach (var channel in _channels.Values)
            _broadcast.SendControlAll(channel.Name, MusicPlaybackCommand.Stop);
    }

    public bool IsAdmin(ICommonSession? session) =>
        session != null && _admins.HasAdminFlag(session, AdminFlags.Admin);

    private void OnSearch(Entity<MusicSpeakerComponent> ent, ref MusicSearchRequestMessage args)
    {
        _ = SearchForActorAsync(ent.Owner, args.Actor, args.Query);
    }

    private async Task SearchForActorAsync(EntityUid speaker, EntityUid actor, string query)
    {
        var (tracks, status) = await _api.SearchAsync(query, _lifetime.Token);
        Remember(tracks);

        Reply(speaker, new MusicSearchResultMessage(tracks.ToArray(), status, query), actor);
    }

    private void OnPlay(Entity<MusicSpeakerComponent> ent, ref MusicPlayRequestMessage args)
    {
        if (!MusicRules.ValidTrackId(args.TrackId, out var id))
            return;

        _ = PlayAsync(ChannelFor(ent.Owner, EntityManager), (uint) GetNetEntity(ent.Owner).Id, id,
            string.Empty, string.Empty);
    }

    public void PlayGlobal(string trackId, string title, string artist) =>
        _ = PlayAsync(MusicChannels.Global, 0, trackId, title, artist);

    public async Task<bool> PlayGlobalAsync(string trackId, string title, string artist) =>
        await PlayAsync(MusicChannels.Global, 0, trackId, title, artist);

    private async Task<bool> PlayAsync(string channelName, uint sourceNetEntity, string trackId, string title,
        string artist)
    {
        if (!Enabled || !MusicRules.ValidTrackId(trackId, out var id))
            return false;

        var channel = Channel(channelName);
        var run = ++channel.RunId;

        var decoded = await _api.FetchAsync(id, _lifetime.Token);
        if (decoded == null || run != channel.RunId)
            return false;

        var wav = await Task.Run(() => MusicTranscoder.WrapWav(decoded.Pcm, decoded.SampleRate, decoded.Channels));
        if (run != channel.RunId)
            return false;

        var meta = Describe(id);
        var shownTitle = MusicRules.Clean(title, MusicConstants.MaxTitleLength);
        var shownArtist = MusicRules.Clean(artist, MusicConstants.MaxArtistLength);
        var track = new MusicTrack(
            id,
            shownTitle.Length > 0 ? shownTitle : meta.Title,
            shownArtist.Length > 0 ? shownArtist : meta.Artist,
            decoded.Duration);

        var frame = MusicFraming.Wrap(channelName, id, wav);

        channel.Frame = frame;
        channel.Current = track;
        channel.SourceNetEntity = sourceNetEntity;
        channel.MaxDistance = MusicConstants.SpeakerMaxDistance;
        channel.Audience.Clear();
        channel.Pending.Clear();
        channel.Position = 0f;
        channel.Status = MusicPlaybackStatus.Downloading;
        Publish();
        RefreshSpeakers();

        var candidates = _broadcast.FilterSessions(sourceNetEntity, channel.MaxDistance);
        var delay = sourceNetEntity == 0 ? _broadcast.SlowestSeconds() : MusicRules.StartDelay(0f);

        foreach (var session in candidates)
            channel.Pending.Add(session);

        _broadcast.SendPrepare(candidates, channelName, id, wav.Length, delay, channel.Gain, sourceNetEntity,
            channel.MaxDistance);

        var delivered = await _broadcast.SendTrackAsync(candidates, frame);

        if (run != channel.RunId)
            return false;

        foreach (var session in delivered)
        {
            channel.Pending.Remove(session);
            channel.Audience.Add(session);
        }

        if (candidates.Length > 0 && delivered.Length == 0)
        {
            _sawmill.Warning("Music {Track} on {Channel} reached no listeners", id, channelName);
            channel.Status = MusicPlaybackStatus.Stopped;
            channel.Current = null;
            channel.Frame = null;
            channel.Pending.Clear();
            Publish();
            RefreshSpeakers();
            return false;
        }

        channel.StartAt = delay;
        channel.Status = MusicPlaybackStatus.Playing;

        _broadcast.SendPlay(channel.Audience, channelName, id, delay, channel.Gain, sourceNetEntity,
            channel.MaxDistance);

        Publish();
        return true;
    }

    public async Task<(MusicTrack[] Tracks, MusicSearchStatus Status)> SearchAsync(string query)
    {
        var (tracks, status) = await _api.SearchAsync(query, _lifetime.Token);
        Remember(tracks);
        return (tracks.ToArray(), status);
    }

    private void OnControl(Entity<MusicSpeakerComponent> ent, ref MusicControlMessage args)
    {
        var channel = ChannelFor(ent.Owner, EntityManager);

        switch (args.Action)
        {
            case MusicControlAction.Pause: Pause(channel); break;
            case MusicControlAction.Resume: Resume(channel); break;
            case MusicControlAction.Stop: Stop(channel); break;
            case MusicControlAction.Next: Next(channel, (uint) GetNetEntity(ent.Owner).Id); break;
        }
    }

    private void OnGain(Entity<MusicSpeakerComponent> ent, ref MusicSetGainMessage args) =>
        SetGain(ChannelFor(ent.Owner, EntityManager), args.Gain);

    private void OnSetTime(Entity<MusicSpeakerComponent> ent, ref MusicSetTimeMessage args)
    {
        var channel = Find(ChannelFor(ent.Owner, EntityManager));
        if (channel?.Current == null)
            return;

        var position = MusicRules.ClampPosition(args.Position, channel.Current.Duration);
        channel.Position = position;
        _broadcast.SendControlTo(channel.Audience, channel.Name, MusicPlaybackCommand.Seek, position, channel.Gain,
            channel.SourceNetEntity, channel.MaxDistance);
        Publish();
    }

    public void Pause(string channelName)
    {
        var channel = Find(channelName);
        if (channel == null || channel.Status != MusicPlaybackStatus.Playing)
            return;

        channel.StartAt = 0f;
        channel.Status = MusicPlaybackStatus.Paused;
        _broadcast.SendControlTo(channel.Audience, channelName, MusicPlaybackCommand.Pause, channel.Position,
            channel.Gain, channel.SourceNetEntity, channel.MaxDistance);
        Publish();
        RefreshSpeakers();
    }

    public void Resume(string channelName)
    {
        var channel = Find(channelName);
        if (channel == null || channel.Status != MusicPlaybackStatus.Paused)
            return;

        channel.StartAt = 0f;
        channel.Status = MusicPlaybackStatus.Playing;
        _broadcast.SendControlTo(channel.Audience, channelName, MusicPlaybackCommand.Play, channel.Position,
            channel.Gain, channel.SourceNetEntity, channel.MaxDistance);
        Publish();
        RefreshSpeakers();
    }

    public void Stop(string channelName)
    {
        var channel = Find(channelName);
        if (channel == null)
            return;

        channel.RunId++;
        channel.Current = null;
        channel.Frame = null;
        channel.Queue.Clear();
        channel.Position = 0f;
        channel.StartAt = 0f;
        channel.PublishTimer = 0f;
        channel.Status = MusicPlaybackStatus.Stopped;
        _broadcast.SendControlAll(channelName, MusicPlaybackCommand.Stop);
        channel.Audience.Clear();
        channel.Pending.Clear();
        Publish();
        RefreshSpeakers();
    }

    public void Next(string channelName, uint speakerNetEntity)
    {
        var channel = Find(channelName);
        if (channel == null)
            return;

        if (channel.Queue.Count == 0)
        {
            Stop(channelName);
            return;
        }

        var next = channel.Queue[0];
        channel.Queue.RemoveAt(0);

        channel.Status = MusicPlaybackStatus.Downloading;
        channel.Position = 0f;
        Publish();

        _ = PlayNextAsync(channelName, next, speakerNetEntity, channel.RunId + 1);
    }

    private async Task PlayNextAsync(string channelName, MusicTrack next, uint speakerNetEntity, int expectedRun)
    {
        if (await PlayAsync(channelName, speakerNetEntity, next.Id, next.Title, next.Artist))
            return;

        var channel = Find(channelName);

        if (channel == null || channel.RunId != expectedRun)
            return;

        if (channel.Queue.Count == 0)
            return;

        var following = channel.Queue[0];
        channel.Queue.RemoveAt(0);
        await PlayNextAsync(channelName, following, speakerNetEntity, channel.RunId + 1);
    }

    public void Enqueue(string channelName, MusicTrack track)
    {
        var channel = Channel(channelName);

        if (channel.Queue.Count >= Math.Clamp(_cfg.GetCVar(MusicCVars.QueueLimit), 1, MusicConstants.MaxQueue))
            channel.Queue.RemoveAt(0);

        channel.Queue.Add(track);
    }

    public void SetGain(string channelName, float gain)
    {
        var channel = Channel(channelName);
        channel.Gain = MusicRules.ClampGain(gain);
        _broadcast.SendControlTo(channel.Audience, channelName, MusicPlaybackCommand.Gain, channel.Position,
            channel.Gain, channel.SourceNetEntity, channel.MaxDistance);
        Publish();
        RefreshSpeakers();
    }

    public int ListenerCount => IoCManager.Resolve<IPlayerManager>().PlayerCount;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var dirty = false;

        foreach (var channel in _channels.Values)
        {
            if (channel.Status != MusicPlaybackStatus.Playing)
                continue;

            var step = frameTime;

            if (channel.StartAt > 0f)
            {
                channel.StartAt -= step;

                if (channel.StartAt > 0f)
                    continue;

                step = -channel.StartAt;
                channel.StartAt = 0f;
            }

            channel.Position += step;

            if (channel.Current != null && channel.Current.Duration > 0f &&
                channel.Position >= channel.Current.Duration)
            {
                Next(channel.Name, channel.SourceNetEntity);
                continue;
            }

            channel.PublishTimer += step;

            if (channel.PublishTimer < 1f)
                continue;

            channel.PublishTimer = 0f;
            dirty = true;
            SyncAudience(channel);
        }

        if (dirty)
            Publish();
    }

    private void SyncAudience(MusicChannel channel)
    {
        if (channel.IsGlobal || channel.Frame == null || channel.Current == null)
            return;

        var run = channel.RunId;

        foreach (var session in IoCManager.Resolve<IPlayerManager>().Sessions)
        {
            if (channel.Audience.Contains(session) || channel.Pending.Contains(session))
                continue;

            if (!session.Channel.IsConnected || !_broadcast.InRange(session, channel.SourceNetEntity,
                    channel.MaxDistance))
                continue;

            channel.Pending.Add(session);
            _ = ResendToAsync(session, channel, run);
        }
    }

    private void OnSpeakerShutdown(Entity<MusicSpeakerComponent> ent, ref ComponentShutdown args)
    {
        var name = ChannelFor(ent.Owner, EntityManager);
        var channel = Find(name);
        if (channel == null)
            return;

        channel.RunId++;
        _broadcast.SendControlAll(name, MusicPlaybackCommand.Stop);
        _channels.Remove(name);
    }

    private void OnOpened(Entity<MusicSpeakerComponent> ent, ref BoundUIOpenedEvent args)
    {
        _ui.SetUiState(ent.Owner, MusicUiKey.Key, BuildState(ChannelFor(ent.Owner, EntityManager)));

        Reply(ent.Owner, new MusicSearchResultMessage([], MusicSearchStatus.Ok), args.Actor);
    }

    public MusicState BuildState(string channelName)
    {
        var channel = Find(channelName);

        return channel != null
            ? BuildState(channel)
            : new MusicState(MusicPlaybackStatus.Stopped, null, 0f, 0f, _defaultGain,
                channelName == MusicChannels.Global, 0, 0);
    }

    private static MusicState BuildState(MusicChannel channel) => new(channel.Status, channel.Current,
        channel.Position, channel.Current?.Duration ?? 0f, channel.Gain, channel.IsGlobal, channel.Audience.Count,
        channel.Audience.Count);

    private void Publish()
    {
        StateChanged?.Invoke();

        var query = EntityQueryEnumerator<MusicSpeakerComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (ui.ClientOpenInterfaces.Count == 0)
                continue;

            _ui.SetUiState(uid, MusicUiKey.Key, BuildState(ChannelFor(uid, EntityManager)));
        }
    }

    private void RefreshSpeakers()
    {
        var query = EntityQueryEnumerator<MusicSpeakerComponent>();
        while (query.MoveNext(out var uid, out _))
        {
            var channel = Find(ChannelFor(uid, EntityManager));
            var active = channel is { Status: MusicPlaybackStatus.Playing } &&
                         (channel.IsGlobal || channel.SourceNetEntity == (uint) GetNetEntity(uid).Id);
            _appearance.SetData(uid, ToggleableVisuals.Enabled, active);
        }
    }

    private void Reply(EntityUid speaker, BoundUserInterfaceMessage message, EntityUid actor) =>
        _ui.ServerSendUiMessage(speaker, MusicUiKey.Key, message, actor);

    public MusicEuiState BuildEuiState() => BuildEuiState(MusicChannels.Global);

    public MusicEuiState BuildEuiState(string channelName)
    {
        var channel = Find(channelName);

        if (channel == null)
        {
            return new MusicEuiState("stopped", null, _defaultGain, 0f, 0f, Enabled, ListenerCount, 0);
        }

        return new MusicEuiState(
            channel.Status.ToString().ToLowerInvariant(),
            channel.Current,
            channel.Gain,
            channel.Current?.Duration ?? 0f,
            channel.Position,
            Enabled,
            ListenerCount,
            channel.Queue.Count);
    }

    private void OnPlayerSpawned(PlayerSpawnCompleteEvent args)
    {
        foreach (var channel in _channels.Values)
        {
            if (channel.Status is not (MusicPlaybackStatus.Playing or MusicPlaybackStatus.Paused) ||
                channel.Frame == null || channel.Current == null)
                continue;

            if (channel.Audience.Contains(args.Player) || channel.Pending.Contains(args.Player))
                continue;

            if (!_broadcast.InRange(args.Player, channel.SourceNetEntity, channel.MaxDistance))
                continue;

            channel.Pending.Add(args.Player);
            _ = ResendToAsync(args.Player, channel, channel.RunId);
        }
    }

    private async Task ResendToAsync(ICommonSession session, MusicChannel channel, int run)
    {
        var frame = channel.Frame;
        var track = channel.Current;

        if (frame == null || track == null)
        {
            channel.Pending.Remove(session);
            return;
        }

        if (!session.Channel.IsConnected)
        {
            channel.Pending.Remove(session);
            return;
        }

        _broadcast.SendPrepare([session], channel.Name, track.Id, frame.Length, 0f, channel.Gain,
            channel.SourceNetEntity, channel.MaxDistance);

        if (!await _broadcast.SendTrackAsync(session, frame))
        {
            channel.Pending.Remove(session);
            return;
        }

        channel.Pending.Remove(session);

        if (run != channel.RunId || !session.Channel.IsConnected)
            return;

        if (channel.Current != track)
            return;

        channel.Audience.Add(session);

        var position = Math.Max(0f, channel.Position);
        var command = channel.Status == MusicPlaybackStatus.Paused
            ? MusicPlaybackCommand.Pause
            : MusicPlaybackCommand.Play;

        _broadcast.SendControl(session, channel.Name, command, position, channel.Gain, channel.SourceNetEntity,
            channel.MaxDistance);
    }
}
