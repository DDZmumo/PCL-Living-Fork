using System;
using PCLCS;
using PCLLF.Presentation.Controls;

namespace PCLLF.Presentation.Shell;

public sealed partial class MusicHost {
    public Func<MyExtraButtonView> Button = null!;
}

// LF ModMusic.vb a3d54c9a898f79609b8715c0c4e4e06937ab974b (LF LICENCE).
// The player, queue and shell handoff are shared with the modern shell.
public sealed partial class MusicRuntime {
    partial void RefreshClassicButton() {
        var button = host.Button();
        int count = Count;
        button.Show = count > 0;
        if (count == 0) return;
        if (State == MusicPlaybackState.Pause) {
            button.Logo = LegacyBaseIcons.IconPlay;
            button.LogoScale = .8;
            button.ToolTip = "已暂停：" + CurrentName +
                (count > 1 ? "\r\n左键恢复播放，右键播放下一曲。" : "\r\n左键恢复播放，右键重新从头播放。");
        } else {
            button.Logo = LegacyBaseIcons.IconMusic;
            button.LogoScale = 1;
            button.ToolTip = "正在播放：" + CurrentName +
                (count > 1 ? "\r\n左键暂停，右键播放下一曲。" : "\r\n左键暂停，右键重新从头播放。");
        }
    }

    private sealed partial class PlaybackRequest {
        internal double LastButtonProgress = double.NaN;
        internal Action? UpdateButton;
    }

    partial void ReportClassicProgress(PlaybackRequest request, double progress) {
        if (progress == request.LastButtonProgress) return;
        request.LastButtonProgress = progress;
        host.Ui(request.UpdateButton ??= CreateButtonUpdate(request));
    }

    // Reuse the dispatcher callback for the track, even when a busy UI is catching up.
    private Action CreateButtonUpdate(PlaybackRequest request) => () => {
        if (IsCurrent(request)) host.Button().Progress = Progress;
    };
}
