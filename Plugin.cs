using System;
using System.IO;
using System.Collections.Generic;
using SurfaceJukebox.Tower;
using UnityEngine;
using SurfaceJukebox.Config;
using SurfaceJukebox.Services;
using LabApi.Events.Handlers;
using LabApi.Features;
using LabApi.Loader;
using LabApi.Loader.Features.Plugins;

namespace SurfaceJukebox;

public sealed class SurfaceJukeboxPlugin : Plugin<JukeboxConfig>
{
    private Services.MainThreadDispatcher? _dispatcher;
    private NeteaseCatalogClient? _netease;
    private AudioDecodeService? _decoder;
    private readonly List<LocalJukebox> _stations = new();
    private readonly Dictionary<string, LocalJukebox> _stationsById = new(StringComparer.Ordinal);
    private readonly Dictionary<byte, string> _controllerSites = new();
    private string? _configRoot;
    private bool _running;

    internal static MusicLibrary? Library { get; private set; }

    public override string Name => "Surface Jukebox";
    public override string Description => "Local wall jukeboxes and an admin tower player with timed lyrics.";
    public override string Author => "114514Pro";
    public override Version Version => new(1, 3, 0);
    public override Version RequiredApiVersion => new(LabApiProperties.CompiledVersion);

    private static string? ReadBridgeToken()
    {
        string? token = Environment.GetEnvironmentVariable("GMP_NETEASE_BRIDGE_TOKEN");
        if (token != null) return token;
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(root)) return null;
        string path = System.IO.Path.Combine(root, "global-music-player",
            LabApi.Features.Wrappers.Server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), "bridge-token");
        try
        {
            if (!System.IO.File.Exists(path)) return null;
            return System.IO.File.ReadAllText(path).TrimEnd('\r', '\n');
        }
        catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
        {
            LabApi.Features.Console.Logger.Warn("[SurfaceJukebox] 无法读取此端口的网易云连接密钥。");
            return null;
        }
    }

    public override void Enable()
    {
        string root = this.GetConfigDirectory().FullName;
        Directory.CreateDirectory(Path.Combine(root, "tower-music"));
        Config.Lyrics ??= new();
        Config.Lyrics.Normalize();
        _dispatcher = new Services.MainThreadDispatcher();
        _decoder = new AudioDecodeService(Config);
        string? bridgeToken = ReadBridgeToken();
        string portSetting = Environment.GetEnvironmentVariable("GMP_NETEASE_BRIDGE_PORT") ?? "18766";
        if (NeteaseCatalogClient.ValidToken(bridgeToken))
        {
            if (ushort.TryParse(portSetting, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ushort port) && port != 0)
                _netease = new NeteaseCatalogClient(bridgeToken!, port);
            else
                LabApi.Features.Console.Logger.Warn("[SurfaceJukebox] 网易云连接端口无效，在线歌单未启用。");
        }
        else if (!string.IsNullOrEmpty(bridgeToken))
            LabApi.Features.Console.Logger.Warn("[SurfaceJukebox] 网易云连接密钥格式无效，在线歌单未启用。");
        var library = new MusicLibrary(Config, root, _dispatcher);
        Library = library;
        _configRoot = root;
        Register("surface", Config.SpeakerControllerId, "地表点唱机", adminTower: false, panelScale: 1f, builtinSource: BuiltinPositionSource.Courtyard);
        if (Config.TowerEnabled)
            Register("tower", Config.TowerSpeakerControllerId, "管理塔点唱机", adminTower: true, panelScale: 1f);
        if (Config.FacilityJukeboxesEnabled)
        {
            Register("scp914", Config.Scp914SpeakerControllerId, "914 点唱机", adminTower: false, panelScale: 1f, builtinSource: BuiltinPositionSource.Scp914);
            Register("warhead", Config.WarheadSpeakerControllerId, "地表核弹室点唱机", adminTower: false, panelScale: 1f, builtinSource: BuiltinPositionSource.Warhead);
            Register("elevator-a", Config.ElevatorASpeakerControllerId, "A 电梯点唱机", adminTower: false, panelScale: 1f, builtinSource: BuiltinPositionSource.ElevatorA);
            Register("elevator-b", Config.ElevatorBSpeakerControllerId, "B 电梯点唱机", adminTower: false, panelScale: 1f, builtinSource: BuiltinPositionSource.ElevatorB);
        }
        _dispatcher.Enable();
        foreach (var station in _stations) station.Enable();
        library.BeginScan();
        ServerEvents.RoundStarted += OnRoundStarted;
        _running = true;
    }

    public void Add(
        string siteId,
        byte controllerId,
        Vector3 localPosition,
        MapGeneration.RoomName roomName,
        Quaternion? rotation = null,
        Vector3? lyricBoardOffset = null,
        string? heading = null)
    {
        Register(siteId, controllerId, heading, false, 1f,
            new JukeboxRegistration(localPosition, roomName, rotation, lyricBoardOffset));
    }

    public void Add(
        string siteId,
        byte controllerId,
        Vector3 worldPosition,
        Quaternion? rotation = null,
        Vector3? lyricBoardOffset = null,
        string? heading = null)
    {
        Register(siteId, controllerId, heading, false, 1f,
            new JukeboxRegistration(worldPosition, rotation, lyricBoardOffset));
    }

    private void Register(
        string siteId,
        byte controllerId,
        string? heading,
        bool adminTower,
        float panelScale,
        JukeboxRegistration? registration = null,
        BuiltinPositionSource builtinSource = BuiltinPositionSource.None)
    {
        if (string.IsNullOrWhiteSpace(siteId))
        {
            LabApi.Features.Console.Logger.Error("[SurfaceJukebox] Skipping station: site id is empty.");
            return;
        }

        if (_stationsById.TryGetValue(siteId, out LocalJukebox? existing))
        {
            if (existing.ControllerId != controllerId)
            {
                LabApi.Features.Console.Logger.Error($"[SurfaceJukebox] Skipping update for {siteId}: speaker controller {controllerId} does not match its existing controller {existing.ControllerId}.");
                return;
            }

            if (registration != null)
            {
                existing.SetRegistration(registration);
            }

            return;
        }

        if (_controllerSites.TryGetValue(controllerId, out string? owner))
        {
            LabApi.Features.Console.Logger.Error($"[SurfaceJukebox] Skipping {siteId}: speaker controller {controllerId} is already in use by {owner}.");
            return;
        }

        if (_decoder == null || _dispatcher == null || _configRoot == null || Library is not { } library)
        {
            LabApi.Features.Console.Logger.Error($"[SurfaceJukebox] Skipping {siteId}: plugin is not enabled.");
            return;
        }

        var station = new LocalJukebox(Config, _decoder, _dispatcher, _configRoot, library, siteId, heading ?? siteId,
            controllerId, adminTower, panelScale, _netease, registration, builtinSource);
        _stations.Add(station);
        _stationsById.Add(siteId, station);
        _controllerSites.Add(controllerId, siteId);
        if (_running)
        {
            station.Enable();
        }
    }

    private void OnRoundStarted()
    {
        foreach (LocalJukebox station in _stations) station.Reset();
        foreach (LocalJukebox station in _stations) station.Prepare();
        foreach (LocalJukebox station in _stations) station.Load();
    }

    public override void Disable()
    {
        _running = false;
        ServerEvents.RoundStarted -= OnRoundStarted;
        foreach (var station in _stations) station.Disable();
        _stations.Clear();
        _stationsById.Clear();
        _controllerSites.Clear();
        Library = null;
        _netease?.Dispose();
        _netease = null;
        _decoder?.Dispose();
        _dispatcher?.Disable();
        _decoder = null;
        _dispatcher = null;
        _configRoot = null;
    }
}

