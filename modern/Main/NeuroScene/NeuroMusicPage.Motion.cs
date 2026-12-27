// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class NeuroMusicPage
{
    private SpringMotion? sectionMotion;
    private readonly MatrixTransform sectionPose = new();
    private double sectionTravel;

    // The shell animates the first visit. Subsequent tabs reuse the same page,
    // so animate only its content grid, below the shell's parallax transform.
    private void AnimateSection(NeuroMusicSection? previous, NeuroMusicSection target)
    {
        if (previous == null || previous == target) return;
        if (!live || !host.IsLoaded || !host.IsVisible || GlassPerformance.Enabled ||
            !MotionPreferences.AllowsAnimation || !owner.GlassView.AnimateInnerPageChanges) {
            StopSectionMotion();
            return;
        }

        if (sectionMotion == null) {
            host.RenderTransformOrigin = new Point(.5, .42);
            host.RenderTransform = sectionPose;
            sectionMotion = new SpringMotion(host, 1, ApplySectionPose, GlassLauncherView.PageSpring) {
                MaxFrameSeconds = GlassLauncherView.TransitionFrameCap
            };
        }
        sectionTravel = ((int)target > (int)previous.Value ? 1 : -1) * GlassLauncherView.PageRise;
        sectionMotion.Snap(0);
        sectionMotion.Retarget(1);
    }

    private void ApplySectionPose(double value)
    {
        double progress = Math.Clamp(value, 0, 1);
        host.Opacity = progress * progress * (3 - 2 * progress);
        double scale = MotionTokens.RevealScale + (1 - MotionTokens.RevealScale) * value;
        sectionPose.Matrix = new Matrix(scale, 0, 0, scale, 0, sectionTravel * (1 - value));
    }

    private void StopSectionMotion()
    {
        if (sectionMotion == null) return;
        if (sectionMotion.IsRunning) sectionMotion.Snap(1);
        if (owner.PageCurrent.Page == FormMain.PageType.Music) return;
        sectionMotion.Dispose();
        sectionMotion = null;
    }
}
