// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using ThemeTransition = PCL.ThemeTransition;
using GlassSidebarPalette = PCL.GlassSidebarPalette;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    private bool _homeTextShadowEnabled;
    private SolidColorBrush _wallpaperBaseBrush, _materialFallbackBrush;
    private bool _blendPalette;
    private (bool DarkText, bool Wallpaper, bool Desktop, bool SystemWallpaper, bool AlphaFallback, bool RailTranslucent, double Density, bool HighContrast, bool IsHome, bool Performance)? _lastPalette;

    private string _sidebarColor = GlassSidebarPalette.FollowWallpaper;
    private int _sidebarStrength = GlassSidebarPalette.DefaultStrength;
    internal IReadOnlyList<Color> WallpaperColors { get; private set; } = [];

    internal void SetSidebarPalette(string value, int strength)
    {
        strength = Math.Clamp(strength, 0, 100);
        if (_sidebarColor == value && _sidebarStrength == strength) return;
        _sidebarColor = value;
        _sidebarStrength = strength;
        ApplySidebarTint(_state.UseDarkText, WallpaperImage.Source is not null, blend: false);
    }

    internal void SetWallpaperColors(IReadOnlyList<Color> colors)
    {
        if (ReferenceEquals(WallpaperColors, colors)) return;
        WallpaperColors = colors;
        if (WallpaperImage.Source != null && !PerformanceMode && !SystemParameters.HighContrast)
            GlassMaterial.SetMinimumBackdropOpacity(BodyFrame, GlassSidebarPalette.PanelFloor(colors, _state.UseDarkText,
                GlassMaterial.GetOpacityMultiplier(this)));
        ApplySidebarTint(_state.UseDarkText, WallpaperImage.Source is not null, blend: false);
    }

    private void ApplySidebarTint(bool darkText, bool wallpaper, bool blend)
    {
        if (SystemParameters.HighContrast) return;
        Color neutral = darkText ? Color.FromArgb(247, 248, 249, 251) : Color.FromArgb(245, 32, 32, 32);
        Color? seed = wallpaper && _sidebarStrength > 0 ? GlassSidebarPalette.Resolve(_sidebarColor, WallpaperColors) : null;
        // Hue, saturation and the luminance cap do not depend on a consumer's opacity.
        var sampled = seed.HasValue ? TonalTint(seed.Value, darkText, 255) : default;
        Color WithAlpha(byte alpha) => Color.FromArgb(alpha, sampled.R, sampled.G, sampled.B);
        Color tint = seed.HasValue ? LerpColor(neutral, WithAlpha(neutral.A), _sidebarStrength / 100d) : neutral;
        SetBrush("GlassChromeBrush", tint, blend);
        SetSidebarFallback(seed.HasValue && !RailTranslucent ? Color.FromRgb(tint.R, tint.G, tint.B) : null);
        // The floating chrome (window buttons, music player and playlist) takes the same tint over its card tone,
        // keeping the card's own transparency.
        Color card = _neutralCard ?? (Resources["GlassCardBrush"] is SolidColorBrush cardBrush ? cardBrush.Color : neutral);
        Color floating = seed.HasValue ? LerpColor(card, WithAlpha(card.A), _sidebarStrength / 100d) : card;
        SetBrush("GlassFloatingBrush", floating, blend);
        // The panels inside the body (the sidebar card here, the pages' cards through GlassPanelTintBrush) take only a
        // slight share of it, so they read as belonging to the rail without losing their neutral, readable body.
        double share = seed is null ? 0 : _sidebarStrength / 100d * PanelTintShare;
        Color tone = seed.HasValue ? sampled : card;
        if (_neutralCard is not null) SetBrush("GlassCardBrush", share > 0 ? LerpColor(card, Color.FromArgb(card.A, tone.R, tone.G, tone.B), share) : card, blend);
        if (PanelTint != (tone, share) )
        {
            PanelTint = (tone, share);
            var panelTint = new SolidColorBrush(tone) { Opacity = share };
            panelTint.Freeze();
            Resources[global::PCL.GlassPanelTint.ResourceKey] = panelTint;
            PanelTintRevision++;
        }
    }

    // How much of the rail's hue the body's panels take (of the rail's own strength): a slight tint.
    private const double PanelTintShare = .34;
    private Color? _neutralCard;
    /// <summary>The tint the body's panels mix in (tone and share); its revision changes whenever it does.</summary>
    internal (Color Tone, double Share) PanelTint { get; private set; }
    internal int PanelTintRevision { get; private set; }

    private bool RailTranslucent => NavigationSurface.IsTransparencyActive ||
        GlassMaterial.GetAlphaFallback(NavigationSurface) && GlassMaterial.AllowsTransparency(NavigationSurface);

    private void SetSidebarFallback(Color? tint)
    {
        // The account card under the rail is the rail's own material: it takes the same tint.
        foreach (GlassSurface surface in new[] { NavigationSurface, AccountCardSurface })
        {
            object current = surface.ReadLocalValue(GlassMaterial.FallbackColorProperty);
            if (tint is Color color)
            {
                if (!Equals(current, color)) GlassMaterial.SetFallbackColor(surface, color);
            }
            else if (current != DependencyProperty.UnsetValue)
            {
                surface.ClearValue(GlassMaterial.FallbackColorProperty);
                surface.ClearValue(GlassMaterial.FallbackBrushProperty);
            }
        }
    }

    // Keep the sampled hue and adapt its tone to the current text palette.
    internal static Color TonalTint(Color color, bool darkText, byte alpha)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), delta = max - min, hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = (g - b) / delta % 6; else if (max == g) hue = (b - r) / delta + 2; else hue = (r - g) / delta + 4;
            hue *= 60; if (hue < 0) hue += 360;
        }
        double lightness = (max + min) / 2, saturation = delta == 0 ? 0 : delta / (1 - Math.Abs(2 * lightness - 1));
        double s = Math.Min(saturation * 1.25, .8), l = darkText ? .87 : .22;
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = l - c / 2;
        (double rr, double gg, double bb) = hue switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
        var tone = Color.FromArgb(alpha, (byte)((rr + m) * 255), (byte)((gg + m) * 255), (byte)((bb + m) * 255));
        if (darkText) return tone;
        // Bright greens and yellows need a deeper tone under the light selection highlight.
        const float maximumLuminance = .045f;
        float luminance = .2126f * tone.ScR + .7152f * tone.ScG + .0722f * tone.ScB;
        if (luminance <= maximumLuminance) return tone;
        float scale = maximumLuminance / luminance;
        var capped = Color.FromScRgb(1, tone.ScR * scale, tone.ScG * scale, tone.ScB * scale);
        capped.A = alpha;
        return capped;
    }

    public void SetWallpaper(ImageSource source) =>
        SetWallpaperDisplay(source, source, source is null ? [] : GlassSidebarPalette.Sample(source));

    private ImageSource? _customWallpaperMaterial;
    private ImageSource? _systemWallpaper;
    private const double SystemWallpaperBlurRadius = 28;
    internal ImageSource? ActiveWallpaperMaterial => GlassMaterial.GetWallpaperSource(ShellRoot);
    internal FrameworkElement ActiveWallpaperHost => GlassMaterial.GetWallpaperHost(ShellRoot) ?? this;

    internal void SetWallpaperDisplay(ImageSource? source, ImageSource? materialSource, IReadOnlyList<Color> colors)
    {
        WallpaperImage.Source = source;
        GlassMaterial.SetIsEnabled(ShellRoot, true);
        SetWallpaperMaterialSource(materialSource);
        GlassMaterial.SetDesktopBackdropEnabled(BodyFrame, source is null && GlassMaterial.GetDesktopBackdropEnabled(ShellRoot));
        ApplyPalette(_state.UseDarkText);
        SetWallpaperColors(colors);
        UpdateWallpaperClip();
    }

    internal void SetWallpaperMaterialSource(ImageSource? source)
    {
        if (_customWallpaperMaterial is { } previous && !ReferenceEquals(previous, source))
            GlassMaterial.ReleaseWallpaperCache(WallpaperImage, previous);
        _customWallpaperMaterial = source;
        UpdateWallpaperMaterial();
    }

    internal void SetSystemWallpaperFallback(ImageSource? source)
    {
        if (ReferenceEquals(_systemWallpaper, source)) return;
        if (_systemWallpaper is { } previous) GlassMaterial.ReleaseWallpaperCache(this, previous);
        _systemWallpaper = source;
        SetSystemWallpaperSurface(NavigationSurface, 0);
        SetSystemWallpaperSurface(AccountCardSurface, 0);
        SetSystemWallpaperSurface(WindowControlsChrome, 0);
        SetSystemWallpaperSurface(MusicDockSurface.Chrome, 24);
        if (_musicDockCompanion is { } playlist) SetSystemWallpaperSurface(playlist.Chrome, 24);
        UpdateWallpaperMaterial();
        ApplyPalette(_state.UseDarkText);
    }

    private void SetSystemWallpaperSurface(GlassSurface surface, double defaultRadius)
    {
        bool fallback = _systemWallpaper is not null;
        if (fallback) {
            GlassMaterial.SetWallpaperSource(surface, _systemWallpaper);
            GlassMaterial.SetWallpaperHost(surface, this);
        } else {
            surface.ClearValue(GlassMaterial.WallpaperSourceProperty);
            surface.ClearValue(GlassMaterial.WallpaperHostProperty);
        }
        surface.BlurRadius = fallback ? SystemWallpaperBlurRadius : defaultRadius;
        surface.PaintsWallpaper = fallback;
    }

    private void UpdateWallpaperMaterial()
    {
        bool useSystemWallpaper = _systemWallpaper is not null && WallpaperImage.Source is null;
        // Performance mode samples no wallpaper: surfaces draw plain colour (see SetPerformanceMode).
        GlassMaterial.SetWallpaperSource(ShellRoot, PerformanceMode ? null : useSystemWallpaper ? _systemWallpaper : _customWallpaperMaterial);
        GlassMaterial.SetWallpaperHost(ShellRoot, useSystemWallpaper ? this : WallpaperImage);
        ApplicationBackdrop.BlurRadius = useSystemWallpaper ? SystemWallpaperBlurRadius : 0;
        ApplicationBackdrop.PaintsWallpaper = useSystemWallpaper;
        // Keep detached surfaces on their own material even while the main panel plays a custom wallpaper.
        foreach (GlassSurface surface in new[] { NavigationSurface, AccountCardSurface })
        {
            GlassMaterial.SetWallpaperSource(surface, _systemWallpaper);
            GlassMaterial.SetWallpaperHost(surface, _systemWallpaper is null ? null : this);
        }
    }

    public void SetDesktopBackdropActive(bool active)
    {
        GlassMaterial.SetDesktopBackdropEnabled(ShellRoot, active);
        GlassMaterial.SetDesktopBackdropEnabled(BodyFrame, active && WallpaperImage.Source is null);
        ApplyPalette(_state.UseDarkText);
    }

    private void ApplyPalette(bool darkText)
    {
        bool highContrast = SystemParameters.HighContrast;
        bool wallpaper = WallpaperImage.Source != null;
        // Performance mode: no blur anywhere. Over a wallpaper the body's panels stay see-through (plain alpha, the
        // wallpaper unblurred behind them); the rail and the window chrome, over the desktop, are opaque.
        bool performance = PerformanceMode;
        bool desktop = !performance && GlassMaterial.GetDesktopBackdropEnabled(ShellRoot);
        bool systemWallpaper = !performance && _systemWallpaper is not null;
        bool alphaFallback = !performance && GlassMaterial.GetAlphaFallback(ShellRoot) && GlassMaterial.AllowsTransparency(ShellRoot);
        bool translucent = wallpaper || desktop || systemWallpaper || alphaFallback;
        // Extra painted layers belong to the solid default background. Glass needs its original alpha and foreground contrast.
        RefreshAmbient(!translucent && !performance && !highContrast, !darkText);
        // The title backing shares the minimum contrast of the page's glass surfaces.
        PageTitleBacking.Visibility = wallpaper && !performance && !_state.IsHome ? Visibility.Visible : Visibility.Collapsed;
        PerformanceTitleBacking.Visibility = wallpaper && performance && !_state.IsHome && !highContrast ? Visibility.Visible : Visibility.Collapsed;
        bool controlsFrost = translucent && !highContrast && WindowControlsChrome.IsTransparencyActive;
        WindowControlsWallpaperFrost.Visibility = controlsFrost ? Visibility.Visible : Visibility.Collapsed;
        double density = translucent ? Math.Clamp(GlassMaterial.GetOpacityMultiplier(this), 0, 1) : 1;
        var paletteKey = (darkText, wallpaper, desktop, systemWallpaper, alphaFallback, RailTranslucent, density, highContrast, _state.IsHome, performance);
        if (_lastPalette == paletteKey) return;
        _blendPalette = _lastPalette is { HighContrast: false } old && old.DarkText != darkText && !highContrast &&
            !ShouldSnapMotion && IsVisible && !HoldsBackdrop && !IsClosing && ThemeTransition.CanBlendPalette;
        _lastPalette = paletteKey;
        // Fade out part of the theme base near the transparent end, leaving enough
        // contrast for the shared foreground colors on bright and dark backdrops.
        double lowDensity = Math.Max(0, 1 - density * 2);
        double backdropOpacity = !highContrast && (desktop || systemWallpaper || alphaFallback)
            ? (darkText ? .70 + .04 * density - .10 * lowDensity : .83 + .02 * density - .11 * lowDensity) : 0;
        GlassMaterial.SetMinimumBackdropOpacity(ShellRoot, backdropOpacity);
        // A sharp wallpaper needs a stronger theme base behind the text. Constrain only the body's density,
        // leaving the rail, the stored slider value and normal frosted mode unchanged.
        bool unblurred = performance && wallpaper && !highContrast;
        if (unblurred) GlassMaterial.SetOpacityMultiplier(BodyFrame, darkText ? .88 + .12 * density : .94 + .06 * density);
        else BodyFrame.ClearValue(GlassMaterial.OpacityMultiplierProperty);
        // Only protect the panels sampling the wallpaper. Painting this over the whole page would
        // change the wallpaper itself and stack the same scrim twice under the controls.
        double cardMinimum = GlassSidebarPalette.PanelFloor(WallpaperColors, darkText, density);
        GlassMaterial.SetMinimumBackdropOpacity(BodyFrame, wallpaper ? (unblurred || highContrast ? 0 : cardMinimum) : backdropOpacity);
        if (wallpaper) GlassMaterial.SetMinimumBackdropOpacity(ApplicationBackdrop, 0);
        else ApplicationBackdrop.ClearValue(GlassMaterial.MinimumBackdropOpacityProperty);
        // With a desktop backdrop the controls already sample the desktop.
        // Fade their copy of the painted body at low density to avoid stacking two tints.
        WindowControlsBodyFrost.Opacity = wallpaper || systemWallpaper ? 1 : 1 - lowDensity;
        ThemeToggleGlyph.Data = (Geometry)Resources[darkText ? "IconThemeMoon" : "IconThemeSun"];
        string themeAction = darkText ? "切换到深色主题" : "切换到浅色主题";
        ThemeToggleButton.ToolTip = themeAction;
        AutomationProperties.SetName(ThemeToggleButton, themeAction);

        if (highContrast)
        {
            foreach (string name in new[] { "GlassWindowBrush", "GlassMainBrush", "GlassSplashBrush", "GlassCardBrush", "GlassChromeBrush" }) SetBrush(name, SystemColors.WindowColor);
            foreach (string name in new[] { "GlassTextBrush", "GlassSecondaryTextBrush", "GlassDangerTextBrush", "HomeTextBrush", "HomeSecondaryTextBrush" }) SetBrush(name, SystemColors.WindowTextColor);
            SetBrush("GlassControlBrush", SystemColors.ControlColor);
            SetBrush("GlassHoverBrush", SystemColors.ControlDarkColor);
            SetBrush("GlassSelectedBrush", SystemColors.HighlightColor);
            SetBrush("GlassListSelectedBrush", SystemColors.HighlightColor);
            SetBrush("GlassOutlineBrush", SystemColors.WindowTextColor);
            SetBrush("GlassNavHoverBrush", SystemColors.ControlColor);
            SetBrush("GlassNavHoverOutlineBrush", SystemColors.WindowTextColor);
            SetBrush("GlassAccentBrush", SystemColors.HighlightColor);
            SetBrush("GlassRailAccentBrush", SystemColors.HighlightTextColor);
            SetBrush("GlassAccentTextBrush", SystemColors.HighlightTextColor);
            SetSidebarFallback(null);
            SetMaterialFallback(SystemColors.WindowColor);
            ApplicationBackdrop.Visibility = Visibility.Visible;
            BodyFrame.Background = Brushes.Transparent;
            WindowControlsBodyFrostBase.Background = Brushes.Transparent;
            WindowControlsBodyFrostBase.BorderBrush = Brushes.Transparent;
            WallpaperImage.Visibility = wallpaper ? Visibility.Hidden : Visibility.Visible;
            WindowControlsWallpaperFrost.Visibility = Visibility.Hidden;
            WorkspaceSurface.Background = SystemColors.WindowBrush;
            ContextStrip.Background = SystemColors.WindowBrush;
            SetHomeTextShadow(false);
            UpdateWallpaperClip();
            return;
        }
        NavigationSurface.TintOpacity = AccountCardSurface.TintOpacity = wallpaper && !systemWallpaper ? 1 : .48;
        WindowControlsChrome.TintOpacity = wallpaper ? .66 : .52;
        // Let WPF render an empty Image after clearing Source. A collapsed Image
        // keeps the last draw command and its bitmap alive without redrawing.
        WallpaperImage.Visibility = Visibility.Visible;
        // Without transparency (performance mode, Windows transparency effects off) the backdrop surface paints its
        // opaque theme base and would cover the wallpaper: with a wallpaper, the wallpaper is the body's backdrop.
        ApplicationBackdrop.Visibility = wallpaper && !GlassMaterial.AllowsTransparency(ApplicationBackdrop) ? Visibility.Collapsed : Visibility.Visible;
        var theme = global::PCL.GlassTheme.For(!darkText);
        if (!ReferenceEquals(Resources[global::PCL.GlassTheme.ResourceKey], theme))
            Resources[global::PCL.GlassTheme.ResourceKey] = theme;
        SetBrush("GlassWindowBrush", desktop || systemWallpaper || alphaFallback ? Color.FromArgb(1, 0, 0, 0) : theme.Window);
        SetBrush("GlassSplashBrush", darkText ? Color.FromArgb(0xC8, 0xF4, 0xF5, 0xF8) : Color.FromArgb(0xB8, 0x14, 0x14, 0x16));
        SetBrush("GlassTextBrush", theme.ShellText);
        SetBrush("GlassDangerTextBrush", theme.DangerText);
        SetBrush("GlassSecondaryTextBrush", theme.Secondary);
        Color mainBase = theme.Main;
        SetBrush("GlassMainBrush", wallpaper ? Colors.Transparent : mainBase);
        // Keep an opaque dark/theme base behind the wallpaper so lowering wallpaper opacity fades to it rather than the desktop.
        if (wallpaper) _wallpaperBaseBrush = ThemeTransition.BlendPaletteBrush(_wallpaperBaseBrush, mainBase, _blendPalette);
        BodyFrame.Background = wallpaper ? _wallpaperBaseBrush : Brushes.Transparent;
        // Without a wallpaper the dark card sits a step above the body (24) so the two read as separate layers.
        Color card = darkText ? Color.FromRgb(255, 255, 255) : wallpaper ? Color.FromRgb(32, 32, 32) : Color.FromRgb(38, 38, 40);
        card.A = unblurred ? (byte)Math.Round(darkText ? 220 + 28 * density : 240 + 15 * density) :
            translucent ? (byte)Math.Round(224 * density) : (byte)255;
        SecondarySurface.TintOpacity = AccountSideSurface.TintOpacity = unblurred ? (darkText ? .81 : .88) : .72;
        // The neutral card tone; ApplySidebarTint mixes a slight share of the rail's hue into it over a wallpaper.
        _neutralCard = card;
        SetBrush("GlassCardBrush", card);
        ApplySidebarTint(darkText, wallpaper, _blendPalette);
        SetBrush("GlassControlBrush", darkText ? Color.FromArgb(231, 232, 237, 243) : Color.FromRgb(51, 51, 51));
        SetBrush("GlassHoverBrush", darkText ? Color.FromRgb(220, 230, 236) : Color.FromRgb(65, 65, 65));
        SetBrush("GlassNavHoverBrush", darkText ? Color.FromArgb(16, 32, 43, 58) : Color.FromArgb(24, 255, 255, 255));
        SetBrush("GlassNavHoverOutlineBrush", darkText ? Color.FromArgb(40, 32, 43, 58) : Color.FromArgb(48, 255, 255, 255));
        // Selections are a same-tone overlay of the panel beneath (lighter in dark mode, darker in light mode).
        SetBrush("GlassSelectedBrush", darkText ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(36, 255, 255, 255));
        SetBrush("GlassListSelectedBrush", darkText ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(26, 255, 255, 255));
        SetBrush("GlassOutlineBrush", darkText ? Color.FromArgb(32, 128, 148, 168) : Color.FromArgb(32, 255, 255, 255));
        // The accent is also the foreground of the selected sidebar item. That
        // item still needs contrast over its selection fill at minimum tint.
        Color accent = global::PCL.GlassPageResources.DefaultAccent(!darkText);
        Color railAccent = backdropOpacity > 0 && lowDensity > 0
            ? LerpColor(accent, darkText ? Color.FromRgb(17, 17, 17) : Colors.White, lowDensity) : accent;
        SetBrush("GlassRailAccentBrush", wallpaper && !darkText ? Colors.White : railAccent);
        SetBrush("GlassAccentBrush", wallpaper ? accent : railAccent);
        SetBrush("GlassAccentTextBrush", theme.OnAccent);
        SetBrush("HomeTextBrush", darkText ? Color.FromRgb(32, 43, 58) : Color.FromRgb(248, 250, 253));
        SetBrush("HomeSecondaryTextBrush", darkText ? theme.Secondary : Color.FromRgb(221, 221, 221));
        SetMaterialFallback(theme.Window);
        SetHomeTextShadow(false);
        WorkspaceSurface.Background = Brushes.Transparent;
        ContextStrip.Background = Brushes.Transparent;
        ContextStrip.BorderBrush = _state.IsHome ? Brushes.Transparent : (Brush)Resources["GlassOutlineBrush"];
        WindowControlsBodyFrostBase.Background = BodyFrame.Background;
        WindowControlsBodyFrostBase.BorderBrush = (Brush)Resources["GlassOutlineBrush"];
        WindowControlsBodyFrostBase.BorderThickness = new Thickness(0, 1, 1, 0);
        UpdateWallpaperClip();
    }

    private void SetHomeTextShadow(bool enabled)
    {
        if (_homeTextShadowEnabled == enabled) return;
        _homeTextShadowEnabled = enabled;
        System.Windows.Media.Effects.DropShadowEffect effect = null;
        if (enabled)
        {
            effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Opacity = .4, Color = Colors.Black };
            effect.Freeze();
        }
        InstanceNameText.Effect = effect;
        InstanceDescriptionText.Effect = effect;
        LaunchStatusText.Effect = effect;
    }

    private void SetMaterialFallback(Color color)
    {
        _materialFallbackBrush = ThemeTransition.BlendPaletteBrush(_materialFallbackBrush, color, _blendPalette);
        if (GlassMaterial.GetFallbackColor(_surfaceMaskHost) != color)
            GlassMaterial.SetFallbackColor(_surfaceMaskHost, color);
        GlassMaterial.SetFallbackBrush(_surfaceMaskHost, _materialFallbackBrush);
    }

    private void SetBrush(string key, Color newColor, bool? blend = null)
    {
        var old = Resources[key] as SolidColorBrush;
        var next = ThemeTransition.BlendPaletteBrush(old, newColor, blend ?? _blendPalette);
        if (!ReferenceEquals(old, next)) Resources[key] = next;
    }

    private static Color LerpColor(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
        return Color.FromArgb(Mix(from.A, to.A), Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }
}
