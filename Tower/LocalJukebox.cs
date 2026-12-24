using System;
using System.IO;
using MapGeneration;
using SurfaceJukebox.Config;
using SurfaceJukebox.Models;
using SurfaceJukebox.Services;
using LabApi.Features.Wrappers;
using Mirror;
using PlayerRoles;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace SurfaceJukebox.Tower;

internal sealed class JukeboxRegistration
{
    private static readonly Vector3 DefaultLyricBoardOffset = new(2.13f, 0f, 0f);
    private readonly bool _roomLocal;
    private readonly RoomName _roomName;

    public Vector3 Position { get; }

    public Quaternion? Rotation { get; }

    public Vector3? LyricBoardOffset { get; }

    public JukeboxRegistration(Vector3 position, RoomName roomName, Quaternion? rotation, Vector3? lyricBoardOffset)
    {
        _roomLocal = true;
        _roomName = roomName;
        Position = position;
        Rotation = rotation;
        LyricBoardOffset = lyricBoardOffset;
    }

    public JukeboxRegistration(Vector3 position, Quaternion? rotation, Vector3? lyricBoardOffset)
    {
        Position = position;
        Rotation = rotation;
        LyricBoardOffset = lyricBoardOffset;
    }

    public JukeboxPlacement? Resolve(string siteId)
    {
        Vector3 worldPosition;
        Quaternion worldRotation;
        if (_roomLocal)
        {
            Room? room = null;
            foreach (Room candidate in Room.List)
            {
                if (candidate.Name == _roomName && !candidate.IsDestroyed)
                {
                    room = candidate;
                    break;
                }
            }

            if (room?.Transform is not { } roomTransform)
            {
                Logger.Error($"无法确定站点“{siteId}”中的房间位置：未找到房间“{ _roomName}”.");
                return null;
            }

            worldPosition = roomTransform.TransformPoint(Position);
            worldRotation = Rotation ?? roomTransform.rotation;
        }
        else
        {
            worldPosition = Position;
            worldRotation = Rotation ?? Quaternion.identity;
        }

        Vector3 lyricBoardPosition = worldPosition + worldRotation * (LyricBoardOffset ?? DefaultLyricBoardOffset);
        return new JukeboxPlacement(worldPosition, worldRotation, lyricBoardPosition, worldRotation);
    }
}

internal sealed class JukeboxPlacement
{
    public Vector3 PanelPosition { get; }

    public Quaternion PanelRotation { get; }

    public Vector3 LyricBoardPosition { get; }

    public Quaternion LyricBoardRotation { get; }

    public JukeboxPlacement(Vector3 panelPosition, Quaternion panelRotation, Vector3 lyricBoardPosition, Quaternion lyricBoardRotation)
    {
        PanelPosition = panelPosition;
        PanelRotation = panelRotation;
        LyricBoardPosition = lyricBoardPosition;
        LyricBoardRotation = lyricBoardRotation;
    }
}

/// <summary>A local transport controlled from its wall panel.</summary>
internal sealed class LocalJukebox
{
    private const float Radius = 25f;
    private readonly byte _controllerId;
    private readonly string _site;
    private readonly bool _adminTower;
    private readonly JukeboxConfig _config;
    private readonly StationLayout _layout = new();
    private readonly TowerAudience _viewers;
    private readonly TowerPanel _panel;
    private readonly TowerLyricBoard _lyrics;
    private readonly TowerJukebox _transport;
    private readonly MusicSpeaker _speaker;
    private JukeboxRegistration? _registration;
    private JukeboxPlacement? _placement;
    private bool _mounted;
    private bool _dirty = true;
    private float _nextRefresh;
    private float _nextPress;

    internal byte ControllerId => _controllerId;

    public LocalJukebox(JukeboxConfig config, AudioDecodeService decoder, Services.MainThreadDispatcher dispatcher,
        string configRoot, MusicLibrary library,
        string site, string heading, byte controllerId, bool adminTower, float panelScale, NeteaseCatalogClient? online,
        JukeboxRegistration? registration = null)
    {
        _config = config;
        _site = site;
        _controllerId = controllerId;
        _adminTower = adminTower;
        _registration = registration;
        _layout.Panel.Scale = panelScale;
        _viewers = new TowerAudience(new TowerArea(_layout), Radius, Radius + 2f);
        _panel = new TowerPanel(_layout, _viewers, adminTower ? heading : $"{heading} · {Radius:0} 米");
        _lyrics = new TowerLyricBoard(_layout, _viewers, config.Lyrics, snapToBoard: adminTower);
        var store = new TowerStateStore(Path.Combine(configRoot, $"{site}-jukebox-state.json"));
        store.Load();
        _speaker = new MusicSpeaker(controllerId, Hears,
            () => Mathf.Clamp01(store.State.VolumePercent / 100f), () => _layout.Panel.Position, Radius, spatial: !adminTower);
        _transport = new TowerJukebox(config, decoder, dispatcher, _speaker, library, store, online);
    }

    /// <summary>Safe on the audio path: any wrapper failure counts as out of range.</summary>
    private bool Hears(Player player)
    {
        if (!_mounted) return false;
        try
        {
            Player? listener = player.Role is RoleTypeId.Spectator or RoleTypeId.Overwatch ? player.CurrentlySpectating : player;
            if (listener?.IsAlive != true) return false;
            if (_adminTower) return new Bounds(_config.TowerBoundsCenter, _config.TowerBoundsSize).Contains(listener.Position);
            return (listener.Position - _layout.Panel.Position).sqrMagnitude < Radius * Radius;
        }
        catch
        {
            return false;
        }
    }

    internal void SetRegistration(JukeboxRegistration registration)
    {
        _registration = registration;
    }

    public void Enable()
    {
        _transport.Changed += OnChanged;
        _transport.Enable();
        StaticUnityMethods.OnUpdate += Update;
    }

    public void Disable()
    {
        StaticUnityMethods.OnUpdate -= Update;
        _transport.Changed -= OnChanged;
        _transport.Disable();
        Clear();
    }

    internal void Reset()
    {
        _transport.Stop(null, out _);
        _speaker.Destroy();
        Clear();
        _placement = null;
        _nextPress = _nextRefresh = 0;
    }

    internal void Prepare()
    {
        _placement = _adminTower ? TowerPlacement() : _registration?.Resolve(_site);
    }

    internal bool Load()
    {
        if (!NetworkServer.active || _placement is not { } placement) return false;
        _layout.Panel.Position = placement.PanelPosition;
        _layout.Panel.Rotation = placement.PanelRotation.eulerAngles;
        _layout.LyricBoardPosition = placement.LyricBoardPosition;
        _layout.LyricBoardRotation = placement.LyricBoardRotation.eulerAngles;
        _layout.BoundsMin = _layout.BoundsMax = placement.PanelPosition;
        try { _panel.Build(Actions()); }
        catch (InvalidOperationException) { Clear(); return false; }
        _mounted = true;
        Logger.Info($"[SurfaceJukebox] {_site} jukebox at {_layout.Panel.Position}, yaw {_layout.Panel.Rotation.y:0}, radius {Radius:0} m.");
        return true;
    }

    private JukeboxPlacement TowerPlacement()
    {
        Vector3 panel = _config.TowerPanelPosition;
        Quaternion rotation = Quaternion.Euler(_config.TowerPanelRotation);
        return new JukeboxPlacement(panel, rotation, _config.TowerLyricBoardPosition, Quaternion.Euler(_config.TowerLyricBoardRotation));
    }

    private void Clear()
    {
        _mounted = false;
        _panel.Clear();
        _lyrics.Clear();
        _viewers.Reset();
        _panel.PageStart = 0;
        _dirty = true;
    }

    private void OnChanged() => _dirty = true;

    private void Update()
    {
        if (!NetworkServer.active) return;
        float now = Time.realtimeSinceStartup;
        if (_mounted && _panel.IsStale)
        {
            Clear();
            Load();
        }
        if (!_mounted) return;

        if (now >= _nextRefresh)
        {
            _nextRefresh = now + 0.25f;
            _viewers.Refresh();
            if (_dirty)
            {
                _panel.Render(_transport, string.Empty);
                _dirty = false;
            }
            if (_viewers.ViewerCount > 0) _panel.RenderProgress(_transport);
        }
        var info = _config.ShowLyrics && _viewers.ViewerCount > 0 && (_transport.State is PlaybackState.Playing or PlaybackState.Paused)
            ? _transport.TrackInfo : null;
        _lyrics.Update(info, _transport.ElapsedSeconds, now);
    }

    private TowerPanelActions Actions() => new()
    {
        PlayPause = p => Press(p, () => _transport.TogglePause(p, out _)),
        Stop = p => Press(p, () => _transport.Stop(p, out _)),
        Previous = p => Press(p, () => _transport.Previous(p, out _)),
        Next = p => Press(p, () => _transport.Next(p, out _)),
        Back = p => Press(p, () => _transport.SeekTo(_transport.ElapsedSeconds - 5f, out _)),
        Forward = p => Press(p, () => _transport.SeekTo(_transport.ElapsedSeconds + 5f, out _)),
        VolumeDown = p => Press(p, () => _transport.SetVolumePercent(_transport.Settings.VolumePercent - 10)),
        VolumeUp = p => Press(p, () => _transport.SetVolumePercent(_transport.Settings.VolumePercent + 10)),
        Mode = p => Press(p, () => _transport.CycleMode()),
        Playlist = p => Press(p, () => { if (_transport.CyclePlaylist(out _)) _panel.PageStart = 0; }),
        Source = p => Press(p, () => { if (_transport.SetSource(!_transport.UsesNetEase, out _)) _panel.PageStart = 0; }),
        PageUp = p => Press(p, () => _panel.PageStart -= TowerPanel.RowsPerPage),
        PageDown = p => Press(p, () => _panel.PageStart += TowerPanel.RowsPerPage),
        Row = (p, index) => Press(p, () => _transport.PlayIndex(index, p, out _)),
    };

    private void Press(Player player, Action action)
    {
        if (!_mounted || !player.IsAlive || (player.Position - _layout.Panel.Position).sqrMagnitude > 16f) return;
        if (_adminTower && !(player.RemoteAdminAccess && player.HasPermission(PlayerPermissions.Broadcasting))) return;
        float now = Time.realtimeSinceStartup;
        if (now < _nextPress) return;
        _nextPress = now + 0.22f;
        action();
        _dirty = true;
    }
}
