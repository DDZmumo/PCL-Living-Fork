// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PCLLF.Presentation.Shell;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>One turntable for the expanded dock. Only the sleeve rotates; the
/// progress ring, centre mark, text and hit targets stay stationary.</summary>
internal sealed class NeuroMusicDisc : Grid, IDisposable
{
    readonly RotateTransform _turn = new();
    readonly Ellipse _record = new() { Fill = new SolidColorBrush(Color.FromRgb(43, 34, 54)) };
    readonly ImageBrush _cover = new() { Stretch = Stretch.UniformToFill };
    readonly Ellipse _label = new() { Width = 16, Height = 16 };
    readonly TextBlock _line;
    readonly Action<Brush> _applyInk;
    readonly Brush _groove = new SolidColorBrush(Color.FromArgb(62, 255, 255, 255));
    DecorationCadence _cadence;
    NeuroLyrics _lyrics = NeuroLyrics.Empty;
    string _track = "", _fallback = "";
    int _request;
    bool _wantsMotion, _disposed, _loading;
    (NeuroSinger singer, bool night, bool contrast)? _palette;
    TimeSpan _nextLyric;
    internal bool IsSpinning { get; private set; }

    internal NeuroMusicDisc(TextBlock line, Action<Brush> applyInk)
    {
        _line = line;
        _applyInk = applyInk;
        Margin = new Thickness(4);
        IsHitTestVisible = false;
        AutomationProperties.SetAutomationId(this, "Neuro.Music.Disc");
        Children.Add(_record);
        foreach (double inset in new[] { 2d, 4d })
            Children.Add(new Ellipse { Stroke = _groove, StrokeThickness = .65, Margin = new Thickness(inset) });
        var sleeve = new Ellipse {
            Fill = _cover, Margin = new Thickness(2.5), RenderTransformOrigin = new Point(.5, .5), RenderTransform = _turn
        };
        RenderOptions.SetBitmapScalingMode(sleeve, BitmapScalingMode.Linear);
        Children.Add(sleeve);
        Children.Add(_label);
        Children.Add(new Image { Source = NeuroMotifs.Gear.Value, Width = 12, Height = 11, Stretch = Stretch.Uniform });
        Loaded += (_, _) => SyncClock();
        Unloaded += (_, _) => StopClock();
        IsVisibleChanged += (_, _) => SyncClock();
    }

    internal void Show(string track, string fallback, TimeSpan position, bool loading = false)
    {
        _fallback = fallback;
        _loading = loading;
        if (_track != track) {
            _track = track;
            _lyrics = NeuroLyrics.Empty;
            _cover.ImageSource = null;
            _turn.Angle = 0;
            _nextLyric = default;
            int request = ++_request;
            if (track.Length > 0) {
                _ = ReadCover(track, request);
                _ = ReadLyrics(track, request);
            }
        }
        SetPalette(track);
        UpdateLine(position);
    }

    void SetPalette(string track)
    {
        NeuroSinger singer = track.Length == 0 ? NeuroSinger.Local : NeuroMusicLibrary.Classify(track);
        if (ModMusic.MusicTrack(track) is { Source: MusicSourceType.Online } info &&
            Enum.TryParse<NeuroSinger>(info.Performer, out var mapped) && Enum.IsDefined(mapped)) singer = mapped;
        bool dark = ModTheme.IsDarkTheme, contrast = SystemParameters.HighContrast;
        if (_palette == (singer, dark, contrast)) return;
        _palette = (singer, dark, contrast);
        var mint = dark ? Color.FromRgb(139, 231, 224) : Color.FromRgb(20, 123, 127);
        var rose = dark ? Color.FromRgb(255, 151, 183) : Color.FromRgb(187, 53, 95);
        Brush ink = contrast ? SystemColors.WindowTextBrush : singer switch {
            NeuroSinger.Neuro => new SolidColorBrush(mint),
            NeuroSinger.Evil => new SolidColorBrush(rose),
            NeuroSinger.Duet => new LinearGradientBrush(mint, rose, 12),
            _ => new SolidColorBrush(dark ? Color.FromRgb(223, 191, 252) : Color.FromRgb(117, 82, 158))
        };
        if (ink.CanFreeze && !ink.IsFrozen) ink.Freeze();
        _label.Fill = ink;
        _applyInk(ink);
    }

    async Task ReadCover(string track, int request)
    {
        try {
            var cover = await NeuroMusicMedia.CoverAsync(track);
            if (!_disposed && request == _request) _cover.ImageSource = cover;
        } catch (Exception error) {
            if (!_disposed && request == _request) MeloongCore.Logger.Warn(error, "无法读取播放器封面");
        }
    }

    async Task ReadLyrics(string track, int request)
    {
        try {
            var lyrics = await NeuroMusicMedia.LyricsAsync(track);
            if (_disposed || request != _request) return;
            _lyrics = lyrics;
            UpdateLine(ModMusic.MusicPosition);
        } catch (Exception error) {
            if (!_disposed && request == _request) MeloongCore.Logger.Warn(error, "无法读取播放器歌词");
        }
    }

    void UpdateLine(TimeSpan position)
    {
        string cue = _loading ? "" : _lyrics.At(position);
        string value = string.IsNullOrWhiteSpace(cue) ? _fallback : cue;
        if (_line.Text == value) return;
        _line.Text = value;
        _line.ToolTip = value;
    }

    internal void SetMotion(bool active)
    {
        _wantsMotion = active;
        SyncClock();
    }

    void SyncClock()
    {
        bool run = !_disposed && _wantsMotion && IsLoaded && IsVisible && MotionPreferences.AllowsAnimation &&
            !SystemParameters.HighContrast;
        if (run == IsSpinning) return;
        if (!run) { StopClock(); return; }
        _cadence = default;
        _nextLyric = default;
        IsSpinning = true;
        DecorationClock.Add(Tick);
    }

    void StopClock()
    {
        if (!IsSpinning) return;
        DecorationClock.Remove(Tick);
        IsSpinning = false;
    }

    void Tick(TimeSpan now)
    {
        if (!IsSpinning || !_cadence.Take(now, 30, out double dt)) return;
        if (ModMusic.MusicState != ModMusic.MusicStates.Play) { StopClock(); return; }
        _turn.Angle = (_turn.Angle + dt * 24) % 360;
        if (now < _nextLyric || ReferenceEquals(_lyrics, NeuroLyrics.Empty)) return;
        _nextLyric = now + TimeSpan.FromMilliseconds(85);
        UpdateLine(ModMusic.MusicPosition);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ++_request;
        StopClock();
        _cover.ImageSource = null;
        _lyrics = NeuroLyrics.Empty;
    }
}
