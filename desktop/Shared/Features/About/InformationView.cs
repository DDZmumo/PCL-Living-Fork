// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using PCLCS.Applications;

namespace PCL;

internal readonly record struct InformationViewport(ScrollViewer Scroll, FrameworkElement Container);

/// <summary>Common page palette and actions. Each frontend supplies a fresh viewport for each view.</summary>
internal abstract class InformationView : ContentControl
{
    protected readonly GlassPageResources _resources;
    private readonly Action<string> _openWebsite;
    internal ScrollViewer Scroll { get; }

    protected InformationView(ScrollViewer scroll, Action<string> openWebsite)
    {
        Scroll = scroll;
        _openWebsite = openWebsite;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
    }

    protected void OpenSite(string address) => LauncherLinks.TryOpen(address, _openWebsite);
    internal void RefreshPalette() => _resources.ApplyPalette();

    internal virtual void Open()
    {
        RefreshPalette();
        Scroll.ScrollToTop();
    }
}
