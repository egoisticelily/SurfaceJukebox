using Logger = LabApi.Features.Console.Logger;

namespace SurfaceJukebox.Tower;

internal enum TowerPlayMode
{
    /// <summary>Play the playlist in order and loop.</summary>
    LoopAll,

    /// <summary>Repeat the current track.</summary>
    LoopOne,

    /// <summary>Shuffle the playlist; every track once before any repeats.</summary>
    Shuffle,

    /// <summary>Play the playlist in order and stop at the end.</summary>
    Sequential,
}

/// <summary>状态保存在点唱机实例中，不进行持久化，插件实例生命周期内有效.</summary>
public sealed class TowerState
{
    public string Playlist { get; set; } = LibrarySnapshot.AllPlaylist;

    public int Mode { get; set; } = (int)TowerPlayMode.LoopAll;

    /// <summary>Tower volume in percent, 0-100.</summary>
    public int VolumePercent { get; set; } = 80;

    /// <summary>Last track path, so the cursor starts where the party left off.</summary>
    public string LastTrack { get; set; } = string.Empty;
}
