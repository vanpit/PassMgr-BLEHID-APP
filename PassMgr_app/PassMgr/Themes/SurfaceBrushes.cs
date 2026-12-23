using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace PassMgr.Themes;

public enum SurfaceProfile
{
    Raised,
    Recessed,
    Pressed,
    Canvas,
    Pigmented
}

public sealed class SurfaceBrushExtension
{
    public Color Color { get; set; }
    public SurfaceProfile Profile { get; set; }
    public Color? EndColor { get; set; }

    public IBrush ProvideValue() => SurfaceBrushes.Get(Color, Profile, EndColor);
}

public sealed class SurfaceColorConverter : IValueConverter
{
    public SurfaceProfile Profile { get; set; } = SurfaceProfile.Pigmented;

    public bool ForForeground { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string hex || !Color.TryParse(hex, out var color))
            return AvaloniaProperty.UnsetValue;

        return ForForeground ? ChooseInk(color) : SurfaceBrushes.Get(color, Profile);
    }

    private static IBrush ChooseInk(Color color)
    {
        static double Linearize(byte channel)
        {
            var srgb = channel / 255.0;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        // Pick the higher-contrast ink at the base stop behind the label/icon.
        var luminance = 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
        return luminance > 0.179 ? Brushes.Black : Brushes.White;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

internal static class SurfaceBrushes
{
    private static readonly Dictionary<(Color, SurfaceProfile, Color?), IBrush> Cache = new();

    internal static IBrush Get(Color color, SurfaceProfile profile = SurfaceProfile.Raised, Color? endColor = null)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue((color, profile, endColor), out var brush))
                return brush;

            // Colors from saved schemes are user-defined. Bound the cache without retaining
            // any controls or view models; resources keep the brushes they already use.
            if (Cache.Count >= 512)
                Cache.Clear();

            brush = Create(color, profile, endColor);
            Cache.Add((color, profile, endColor), brush);
            return brush;
        }
    }

    private static IBrush Create(Color color, SurfaceProfile profile, Color? endColor)
    {
        var (rim, left, right, edge) = profile switch
        {
            SurfaceProfile.Recessed => (-0.30, -0.16, 0.035, 0.065),
            SurfaceProfile.Pressed => (-0.25, -0.15, -0.04, 0.04),
            SurfaceProfile.Canvas => (0.018, 0.01, -0.45, -0.48),
            // Modest illumination on saturated controls with white labels.
            SurfaceProfile.Pigmented => (0.09, 0.025, -0.12, -0.20),
            _ => (0.13, 0.065, -0.12, -0.19)
        };

        return new ImmutableLinearGradientBrush(new[]
        {
            new ImmutableGradientStop(0, Shade(color, rim)),
            new ImmutableGradientStop(0.075, Shade(color, left)),
            new ImmutableGradientStop(0.40, color),
            new ImmutableGradientStop(0.94, Shade(endColor ?? color, right)),
            new ImmutableGradientStop(1, Shade(endColor ?? color, edge))
        }, startPoint: RelativePoint.TopLeft, endPoint: new RelativePoint(1, 0.1, RelativeUnit.Relative));
    }

    private static Color Shade(Color color, double amount)
    {
        var target = amount < 0 ? 0 : 255;
        var weight = Math.Abs(amount);
        byte Mix(byte channel) => (byte)Math.Round(channel + (target - channel) * weight);
        return new Color(color.A, Mix(color.R), Mix(color.G), Mix(color.B));
    }
}
