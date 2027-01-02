// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed class MediaVisualizer : Control
{
    private readonly MediaMusic player;
    private readonly DispatcherTimer timer = new();
    private readonly double[] levels = new double[80];
    private MusicSpectrum? spectrum;
    private bool line;
    private Workbench? model;

    public MediaVisualizer(MediaMusic player)
    {
        this.player = player;
        IsVisible = false;
        timer.Tick += (_, _) =>
        {
            if (!player.Playing) { Stop(); return; }
            if (spectrum?.TryUpdate(levels) == true) InvalidateVisual();
        };
    }

    public void Update(Workbench vm, bool active)
    {
        if (!active || !player.Playing || !vm.Data.MusicVisualizer || vm.Data.VisualMode == 2) { Stop(); return; }
        model = vm;
        timer.Interval = TimeSpan.FromMilliseconds(1000d / (vm.Data.VisualMode == 0 ? 60 : 30));
        line = vm.Data.MusicLineStyle;
        player.Samples.CaptureEnabled = true;
        spectrum ??= new MusicSpectrum(player.Samples);
        IsVisible = true;
        timer.Start();
    }

    public void Stop()
    {
        if (!IsVisible) return;
        timer.Stop();
        model = null;
        spectrum = null;
        IsVisible = false;
        player.Samples.CaptureEnabled = false;
        Array.Clear(levels);
    }

    public override void Render(DrawingContext context)
    {
        if (model == null || Bounds.Width <= 0) return;
        var colors = Wallpaper.Scene(model)?.Palette.Colors;
        var choice = model.Data.MusicVisualizerColor;
        var color = WallpaperPalette.Parse(choice, out var custom) ? custom :
            choice != "default" && colors is { Length: > 0 } ? colors[0] :
            model.Dark ? Colors.White : Color.Parse("#21508A");
        var brush = new SolidColorBrush(color, line ? .84 : .56);
        double step = Bounds.Width / levels.Length;
        var pen = new Pen(brush, line ? 2.4 : step * .65, lineCap: PenLineCap.Round);
        Point previous = new(0, Bounds.Height);
        for (int i = 0; i < levels.Length; i++)
        {
            double x = step * (i + .5);
            var tip = new Point(x, Bounds.Height - levels[i] * (Bounds.Height - 8));
            context.DrawLine(pen, line ? previous : new Point(x, Bounds.Height), tip);
            previous = tip;
        }
    }
}
