// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

public enum MusicOrder { Sequential, Shuffle, RepeatOne }
public enum MusicGamePolicy { Keep, PlayInGame, PauseInGame }

public sealed partial class WorkspaceData
{
    public List<string> MusicFiles { get; set; } = [];
    public bool IncludeMusicFolder { get; set; } = true;
    public int MusicVolume { get; set; } = 500;
    public bool MusicAuto { get; set; } = true;
    public MusicOrder MusicMode { get; set; }
    public MusicGamePolicy MusicPolicy { get; set; }
    public bool MusicVisualizer { get; set; }
    public bool MusicLineStyle { get; set; }
    public string MusicVisualizerColor { get; set; } = "wallpaper";

    public void ResetMusicSettings()
    {
        MusicVolume = 500;
        MusicAuto = true;
        MusicMode = MusicOrder.Sequential;
        MusicPolicy = MusicGamePolicy.Keep;
        MusicVisualizer = MusicLineStyle = false;
        MusicVisualizerColor = "wallpaper";
    }
}
