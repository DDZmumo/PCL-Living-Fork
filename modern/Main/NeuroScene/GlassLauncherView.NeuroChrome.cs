// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Data;
using PCL;
using Path = System.Windows.Shapes.Path;

namespace PCLLF.Wpf.Glass;

public partial class GlassLauncherView
{
    readonly Image _instanceArt = new() {
        IsHitTestVisible = false, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center
    };

    internal Border NeuroPageTint { get; } = new() { IsHitTestVisible = false, Opacity = 0 };

    double _wallpaperVisibility = 1;
    void UpdateNeuroPageTint() => NeuroPageTint.Opacity = (1 - _homeProgress) * _wallpaperVisibility;

    internal void SetNeuroWallpaperVisibility(double amount)
    {
        _wallpaperVisibility = amount;
        UpdateNeuroPageTint();
    }

    internal void RefreshNeuroLayout()
    {
        SetPageInset(PageContent);
        SetPageInset(AlternatePageContent);
        UpdateLaunchCardPlacement();
    }

    void InitializeNeuroChrome()
    {
        // A narrow dock and small, paper-like glass windows. Neither selection
        // carries a stroke: focus and pointer feedback remain separate layers.
        NavPlayGlyph.SetBinding(Path.FillProperty, new Binding(nameof(Control.Foreground)) { Source = NavLaunch });
        NavPlayGlyph.StrokeThickness = .75;
        // Keep the height and clickable area of the collapsed brand intact.
        var insignia = new Image { Width = 25, Height = 23, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 0),
            IsHitTestVisible = false, Stretch = Stretch.Uniform };
        insignia.SetResourceReference(Image.SourceProperty, "NeuroHeartGear");
        RenderOptions.SetBitmapScalingMode(insignia, BitmapScalingMode.HighQuality);
        insignia.SetBinding(OpacityProperty, new Binding(nameof(Opacity)) { Source = RailBrandText });
        insignia.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = RailBrandText });
        RailBrandText.Margin = new Thickness(57, 0, 43, 0);
        NavigationHeaderEndcap.Children.Add(insignia);
        NavigationSurface.CornerRadius = AccountCardSurface.CornerRadius = new CornerRadius(15);
        SecondarySurface.CornerRadius = AccountSideSurface.CornerRadius = new CornerRadius(12);
        WindowControlsChrome.CornerRadius = new CornerRadius(10);
        NavSelection.CornerRadius = new CornerRadius(10);
        SidebarSelection.CornerRadius = new CornerRadius(8);
        NavSelection.SetResourceReference(Border.BackgroundProperty, "NeuroActiveTile");
        SidebarSelection.SetResourceReference(Border.BackgroundProperty, "NeuroActiveRow");
        ContextStrip.BorderThickness = NavSelection.BorderThickness = SidebarSelection.BorderThickness = new Thickness(0);
        ContextStrip.BorderBrush = NavSelection.BorderBrush = SidebarSelection.BorderBrush = null;

        // FloatingScreens shares this tint across the window boundary.
        NeuroPageTint.SetResourceReference(Border.BackgroundProperty, "NeuroReadingTint");
        WallpaperViewport.Children.Insert(WallpaperViewport.Children.IndexOf(ModalVideoFrost), NeuroPageTint);
        var titleHost = (Grid)SecondaryTitleText.Parent;
        SecondaryTitleText.TextTrimming = TextTrimming.CharacterEllipsis;
        SecondaryTitleText.Margin = new Thickness(10, 18, 54, 0);
        var clips = new Canvas {
            Width = 40, Height = 24, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 20, 8, 0), IsHitTestVisible = false
        };
        clips.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = SecondaryTitleText });
        AddClip("M3,12 C-2,4 6,1 10,7 C14,1 22,4 17,12 L10,19Z", "NeuroClipBlue");
        AddClip("M19,12 C15,5 23,2 26,7 C31,2 38,6 34,12 L26,20Z M27,7 L24,11 L28,13 L25,17", "NeuroClipRose");
        titleHost.Children.Add(clips);
        void AddClip(string geometry, string key)
        {
            var path = new Path { Data = Geometry.Parse(geometry), StrokeThickness = 1.85,
                StrokeLineJoin = PenLineJoin.Round, StrokeEndLineCap = PenLineCap.Round };
            path.SetResourceReference(Path.StrokeProperty, key);
            clips.Children.Add(path);
        }

        // Keep the real instance image and its bindings on top of the miniature windows.
        var iconHost = (Grid)InstanceImage.Parent;
        iconHost.Width = 180;
        RenderOptions.SetBitmapScalingMode(_instanceArt, BitmapScalingMode.HighQuality);
        iconHost.Children.Insert(0, _instanceArt);
        InstanceDescriptionText.SetResourceReference(TextBlock.ForegroundProperty, "GlassSecondaryTextBrush");
        InstanceNameText.Margin = new Thickness(0, 12, 0, 0);
        ExpandButton.SetResourceReference(Control.BackgroundProperty, "NeuroQuietButton");
        PrimaryActions.ColumnDefinitions[0].Width = PrimaryActions.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        PrimaryActions.ColumnDefinitions[1].Width = new GridLength(8);
        PrimaryActions.Margin = new Thickness(2, 0, 2, 8);
        LabelAction(SelectInstanceButton);
        LabelAction(InstanceSettingsButton);
        NeuroCardPins.Attach(SecondaryContent, NeuroCardPins.Kind.Heart, -23, -11);
        InitializePostcards();
        InitializeNeuroParallax();
        InitializeNeuroButtons();
        static void LabelAction(Button action)
        {
            var icon = (Path)action.Content;
            action.Content = null;
            icon.Width = icon.Height = 15;
            icon.Margin = new Thickness(0, 0, 7, 0);
            var label = new TextBlock {
                VerticalAlignment = VerticalAlignment.Center, FontSize = 13, FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            label.SetBinding(TextBlock.TextProperty, new Binding { Path = new PropertyPath(AutomationProperties.NameProperty), Source = action });
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(label, 1);
            content.Children.Add(icon);
            content.Children.Add(label);
            action.Content = content;
            action.Width = double.NaN;
            action.HorizontalAlignment = HorizontalAlignment.Stretch;
            action.Padding = new Thickness(3, 0, 3, 0);
            action.SetResourceReference(Control.BackgroundProperty, "NeuroQuietButton");
        }
    }

    void ApplyNeuroChrome(bool light)
    {
        ApplyNeuroButtons(light);
        NeuroCardPins.ApplyPalette(Resources, SystemParameters.HighContrast);
        Resources["NeuroCompactDrawing"] = SystemParameters.HighContrast ? null : NeuroMotifs.Compact.Value;
        Resources["NeuroHeartGear"] = SystemParameters.HighContrast ? null : NeuroMotifs.Gear.Value;
        Resources["NeuroDetailDrawing"] = SystemParameters.HighContrast ? null : NeuroMotifs.Detail(light);
        Resources["NeuroBeatDrawing"] = SystemParameters.HighContrast ? null : NeuroMotifs.Beats(light);
        _lightPhotos = light;
        RefreshPostcards();
        NeuroPageTint.Visibility = SystemParameters.HighContrast ? Visibility.Collapsed : Visibility.Visible;
        // Option checkboxes use the window text colour, even in high contrast.
        DependencyCard.SetResourceReference(Border.BackgroundProperty, SystemParameters.HighContrast
            ? SystemColors.WindowBrushKey : "GlassSelectedBrush");
        if (SystemParameters.HighContrast)
        {
            Resources["NeuroActiveTile"] = Resources["NeuroActiveRow"] = SystemColors.HighlightBrush;
            Resources["NeuroActiveInk"] = SystemColors.HighlightTextBrush;
            Resources["NeuroQuietButton"] = SystemColors.ControlBrush;
            Resources["NeuroClipBlue"] = Resources["NeuroClipRose"] = Brushes.Transparent;
            _instanceArt.Visibility = Visibility.Collapsed;
            return;
        }
        SetBrush("NeuroLoadingBackground", light ? Color.FromRgb(255, 248, 246) : Color.FromRgb(32, 27, 42));
        SetBrush("NeuroLoadingPink", light ? Color.FromRgb(242, 104, 155) : Color.FromRgb(255, 139, 188));
        SetBrush("NeuroLoadingCoral", light ? Color.FromRgb(232, 106, 106) : Color.FromRgb(248, 177, 169));
        SetBrush("NeuroClipBlue", light ? Color.FromRgb(36, 117, 146) : Color.FromRgb(157, 223, 240));
        SetBrush("NeuroClipRose", light ? Color.FromRgb(172, 43, 87) : Color.FromRgb(255, 162, 185));
        SetBrush("NeuroReadingTint", light ? Color.FromArgb(108, 255, 246, 242) : Color.FromArgb(149, 32, 23, 42));
        _instanceArt.Visibility = Visibility.Visible;
        _instanceArt.Source = light ? DayWindows.Value : NightWindows.Value;
        // The large rose tile marks the current route. The more compact page
        // selector uses the same colour family at a lower density.
        SetBrush("NeuroActiveTile", light ? Color.FromRgb(185, 55, 94) : Color.FromRgb(255, 162, 185));
        SetBrush("NeuroActiveInk", light ? Colors.White : Color.FromRgb(46, 24, 40));
        SetBrush("NeuroActiveRow", light ? Color.FromArgb(214, 255, 216, 226) : Color.FromArgb(208, 96, 51, 74));
        SetBrush("NeuroQuietButton", light ? Color.FromArgb(142, 255, 255, 255) : Color.FromArgb(31, 255, 235, 246));
    }

    // The homepage keeps the installed instance artwork in front of two
    // small, quiet windows. Photos belong to the navigation and inner pages.
    static readonly Lazy<DrawingImage> DayWindows = new(() => DrawInstanceWindows(false));
    static readonly Lazy<DrawingImage> NightWindows = new(() => DrawInstanceWindows(true));

    static DrawingImage DrawInstanceWindows(bool dark)
    {
        var group = new DrawingGroup();
        static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        using (var dc = group.Open()) {
            var pink = Paint(dark ? "#F392AF" : "#E46D91");
            var sky = Paint(dark ? "#87D6F1" : "#65BAD8");
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 180, 106));

            void Pane(double x, double y, double w, double h, Brush edge, Brush paper, Brush head)
            {
                dc.DrawRoundedRectangle(paper, new Pen(edge, 1.25), new Rect(x, y, w, h), 4, 4);
                dc.DrawRoundedRectangle(head, null, new Rect(x + .6, y + .6, w - 1.2, 10), 3, 3);
                dc.DrawRectangle(head, null, new Rect(x + .6, y + 7, w - 1.2, 4));
                for (int i = 0; i < 3; i++)
                    dc.DrawEllipse(edge, null, new Point(x + 7 + i * 5, y + 5.6), 1.35, 1.35);
            }
            Pane(58, 10, 94, 64, sky, Paint(dark ? "#DF30465B" : "#E5DAF4FE"), Paint(dark ? "#485F76" : "#B3E4F5"));
            Pane(28, 26, 97, 64, pink, Paint(dark ? "#EE493247" : "#F5FFF4EF"), Paint(dark ? "#75435E" : "#FFD0DE"));
            dc.DrawGeometry(pink, null, Geometry.Parse("M42,60 C34,54 34,50 38,49 Q41,48 42,51 Q44,48 47,49 C51,50 50,54 42,60Z"));
            var star = Geometry.Parse("M0,-7 Q1,-1 6,0 Q1,1 0,7 Q-1,1 -6,0 Q-1,-1 0,-7Z");
            void Spark(double x, double y, double scale, Brush color) {
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
                dc.DrawGeometry(color, null, star);
                dc.Pop();
            }
            Spark(18, 22, .85, pink);
            dc.DrawImage(NeuroMotifs.Drone.Value, new Rect(121, 2, 59, 39.33));
            Spark(161, 67, 1.05, sky);
            Spark(149, 82, .5, pink);
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    readonly Image _sidebarPhoto = new() { IsHitTestVisible = false, Width = 182, Height = 112, Stretch = Stretch.Uniform };
    readonly Button _postcardButton = new() { Visibility = Visibility.Collapsed, Background = Brushes.Transparent,
        BorderThickness = new Thickness(), Padding = new Thickness(), HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
    readonly Grid _railPhotoSlot = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly Image _railPhoto = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        Width = 154, Height = 58, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 6, 0, 12) };
    bool _lightPhotos;
    FormMain.PageType _lastPostcardPage;
    int _musicPhotoIndex = -1;
    (int Page, bool Light)? _photoKey;

    void InitializePostcards()
    {
        // Decorations never participate in the scroller's desired size or
        // selection index. They only occupy the spare area below actual rows.
        RenderOptions.SetBitmapScalingMode(_sidebarPhoto, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_railPhoto, BitmapScalingMode.HighQuality);
        Grid.SetRow(_postcardButton, 1);
        _postcardButton.Style = (Style)Resources["GlassButton"];
        _postcardButton.Content = _sidebarPhoto;
        _postcardButton.SetBinding(OpacityProperty, new Binding(nameof(Opacity)) { Source = SideRail });
        AutomationProperties.SetAutomationId(_postcardButton, "Neuro.Postcard");
        _postcardButton.Click += (_, _) => (_postcardButton.Tag as NeuroPostcards.Postcard)?.CopySource();
        SecondaryContent.Children.Add(_postcardButton);
        // Reserve the toggle's actual measured height. The star row receives
        // only unused space and clips any motion before it reaches the button.
        NavigationRailContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(RailToggleButton, 3);
        Grid.SetRowSpan(RailPackMode, 2);
        Grid.SetRow(_railPhotoSlot, 2);
        _railPhotoSlot.Children.Add(_railPhoto);
        NavigationRailContent.Children.Insert(0, _railPhotoSlot);
        // Never initialize the WebP decoder in an expansion animation.
        Dispatcher.InvokeAsync(() => {
            if (_disposed) return;
            _railPhoto.Source = NeuroPostcards.Reading.Value;
            RefreshPostcards();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        _railPhoto.SetBinding(OpacityProperty, new Binding(nameof(Opacity)) { Source = NavOtherText });
        SidebarScroller.ScrollChanged += (_, _) => RefreshPostcards();
        SidebarPanel.SizeChanged += (_, _) => RefreshPostcards();
        _railPhotoSlot.SizeChanged += (_, _) => RefreshPostcards();
        RailPackMode.IsVisibleChanged += (_, _) => RefreshPostcards();
        NavOtherText.IsVisibleChanged += (_, _) => RefreshPostcards();
    }

    void RefreshPostcards()
    {
        // Count committed route changes, not palette, selection, or layout refreshes.
        var page = (FormMain.PageType)_shownSidebar.Page;
        if (page != _lastPostcardPage) {
            _lastPostcardPage = page;
            _photoKey = null;
            if (page == FormMain.PageType.Music)
                _musicPhotoIndex = (_musicPhotoIndex + 1) % NeuroPostcards.Gallery.Length;
        }
        bool allowed = !SystemParameters.HighContrast;
        bool show = allowed && !_shownSidebar.Home && _hasSidebar && _sidebarCustom == null &&
            SidebarScroller.ViewportHeight - SidebarPanel.DesiredSize.Height >= 124 &&
            SidebarScroller.ViewportWidth >= _sidebarPhoto.Width;
        if (show && _photoKey != (_shownSidebar.Page, _lightPhotos)) {
            _photoKey = (_shownSidebar.Page, _lightPhotos);
            var (card, image) = NeuroPostcards.Sidebar(page, _musicPhotoIndex, _lightPhotos);
            _sidebarPhoto.Source = image;
            if (card != null && _postcardButton.Tag != card) {
                _postcardButton.Tag = card;
                string copy = $"单击复制来源  ·  {card.Title}";
                AutomationProperties.SetName(_postcardButton, $"{card.Byline}，{copy}");
                _postcardButton.ToolTip = new StackPanel { Children = {
                    new TextBlock { Text = card.Byline, Style = null, FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = copy, Style = null, FontSize = 11, Opacity = .8, Margin = new Thickness(0, 3, 0, 0) }
                } };
            }
        }
        _postcardButton.Visibility = show && _sidebarPhoto.Source != null ? Visibility.Visible : Visibility.Collapsed;

        // During travel ApplyAccountCard lays out the rail for the collapsed
        // account card. Reserve the full travel once so short rails cannot
        // flash a photo as the toggle moves or trigger layout on every frame.
        double travel = _railSliding ? AccountCardExpandedHeight - AccountCardCollapsedHeight : 0;
        bool rail = allowed && NavOtherText.IsVisible && !RailPackMode.IsVisible &&
            _railPhotoSlot.ActualWidth >= _railPhoto.Width + 8 &&
            _railPhotoSlot.ActualHeight - travel >= _railPhoto.Height + _railPhoto.Margin.Top + _railPhoto.Margin.Bottom;
        _railPhoto.Visibility = rail && _railPhoto.Source != null ? Visibility.Visible : Visibility.Collapsed;
    }
}
