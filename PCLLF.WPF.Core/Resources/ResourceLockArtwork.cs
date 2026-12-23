// SPDX-License-Identifier: MPL-2.0
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShapePath = System.Windows.Shapes.Path;

namespace PCLCS;

/// <summary>Leave the original thumbnail untouched, including late artwork and disabled badges.</summary>
public sealed class ResourceLockArtwork : Grid {
    public const string LockIcon = "M6,10 V7 A6,6 0 0 1 18,7 V10 H16 V7 A4,4 0 0 0 8,7 V10 Z" + Body;
    public const string UnlockIcon = "M6,10 V7 A6,6 0 0 1 18,7 H16 A4,4 0 0 0 8,7 V10 Z" + Body;
    private const string Body = " M5,10 H19 Q21,10 21,12 V20 Q21,22 19,22 H5 Q3,22 3,20 V12 Q3,10 5,10 Z M5,12 V20 H19 V12 Z M11,14 H13 V18 H11 Z";
    private readonly Image gray = new() { Stretch = Stretch.Uniform };
    private readonly Border badge;
    private Image? source;
    private double sourceOpacity;

    private ResourceLockArtwork(double size) {
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        gray.Clip = new RectangleGeometry(new Rect(0, 0, size, size), 6, 6);
        Children.Add(gray);
        badge = new Border {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Width = 15, Height = 15, CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(235, 40, 40, 40)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(145, 255, 255, 255)), BorderThickness = new Thickness(.8),
            Child = new ShapePath { Data = Geometry.Parse(LockIcon), Fill = Brushes.White,
                Width = 8, Height = 9.5, Stretch = Stretch.Uniform }
        };
        Children.Add(badge);
    }

    public static void Set(Grid container, Image? image, double size, bool disabled = false) {
        var overlay = container.Children.OfType<ResourceLockArtwork>().FirstOrDefault();
        if (overlay is null) {
            if (image is null) return;
            overlay = new ResourceLockArtwork(size);
            container.Children.Add(overlay);
        }
        overlay.badge.VerticalAlignment = disabled ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        overlay.Show(image);
    }

    private void Show(Image? image) {
        if (source == image) return;
        if (source is not null) source.SetCurrentValue(OpacityProperty, sourceOpacity);
        source = image;
        Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        if (image is null) {
            BindingOperations.ClearBinding(gray, Image.SourceProperty);
            return;
        }
        // Only composite the grayscale bitmap. Drawing the original underneath would
        // tint translucent pixels and double their alpha, especially on antialiased edges.
        sourceOpacity = image.Opacity;
        gray.Opacity = sourceOpacity;
        gray.Stretch = image.Stretch;
        image.SetCurrentValue(OpacityProperty, 0d);
        gray.SetBinding(Image.SourceProperty, new Binding {
            Source = image, Path = new PropertyPath(Image.SourceProperty),
            Mode = BindingMode.OneWay, Converter = GrayConverter.Instance
        });
    }

    private sealed class GrayConverter : IValueConverter {
        internal static readonly GrayConverter Instance = new();
        public object? Convert(object value, Type type, object parameter, CultureInfo culture) {
            if (value is not BitmapSource bitmap || bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0) return null;
            // Only rasterize thumbnail-sized pixels. Preserve transparency in the premultiplied channels.
            double factor = Math.Min(1, 68d / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
            if (factor < 1) bitmap = new TransformedBitmap(bitmap, new ScaleTransform(factor, factor));
            var pixels = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
            int stride = pixels.PixelWidth * 4;
            byte[] buffer = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(buffer, stride, 0);
            for (int i = 0; i < buffer.Length; i += 4)
                buffer[i] = buffer[i+1] = buffer[i+2] = (byte)((29 * buffer[i] + 150 * buffer[i+1] + 77 * buffer[i+2]) >> 8);
            var result = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, buffer, stride);
            result.Freeze();
            return result;
        }
        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
