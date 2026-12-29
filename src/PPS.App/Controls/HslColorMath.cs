using System;
using System.Windows.Media;

namespace PPS.App.Controls;

/// <summary>HSL/RGB conversion helpers used by the PPS inline colour spectrum.</summary>
public static class HslColorMath
{
    /// <summary>Converts RGB to HSL. Hue is in degrees [0, 360); S and L are [0, 1].</summary>
    public static HslColor RgbToHsl(Color color)
    {
        var r = color.R / 255d;
        var g = color.G / 255d;
        var b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var lightness = (max + min) / 2d;

        if (delta <= double.Epsilon)
            return new HslColor(0d, 0d, lightness);

        var denominator = 1d - Math.Abs(2d * lightness - 1d);
        var saturation = denominator <= double.Epsilon ? 0d : delta / denominator;

        double hue;
        if (max == r) hue = 60d * (((g - b) / delta) % 6d);
        else if (max == g) hue = 60d * (((b - r) / delta) + 2d);
        else hue = 60d * (((r - g) / delta) + 4d);

        if (hue < 0d) hue += 360d;
        return new HslColor(NormalizeHue(hue), Clamp01(saturation), Clamp01(lightness));
    }

    /// <summary>Converts HSL to RGB with a caller-selected alpha channel.</summary>
    public static Color HslToRgb(double hueDegrees, double saturation, double lightness, byte alpha = 255)
    {
        var hue = NormalizeHue(hueDegrees);
        var s = Clamp01(saturation);
        var l = Clamp01(lightness);
        var c = (1d - Math.Abs(2d * l - 1d)) * s;
        var sector = hue / 60d;
        var x = c * (1d - Math.Abs(sector % 2d - 1d));
        var m = l - c / 2d;

        double r, g, b;
        if (sector < 1d) (r, g, b) = (c, x, 0d);
        else if (sector < 2d) (r, g, b) = (x, c, 0d);
        else if (sector < 3d) (r, g, b) = (0d, c, x);
        else if (sector < 4d) (r, g, b) = (0d, x, c);
        else if (sector < 5d) (r, g, b) = (x, 0d, c);
        else (r, g, b) = (c, 0d, x);

        return Color.FromArgb(alpha, ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    public static Color HslToRgb(HslColor hsl, byte alpha = 255) =>
        HslToRgb(hsl.Hue, hsl.Saturation, hsl.Lightness, alpha);

    private static double NormalizeHue(double hue)
    {
        if (double.IsNaN(hue) || double.IsInfinity(hue)) return 0d;
        var normalized = hue % 360d;
        return normalized < 0d ? normalized + 360d : normalized;
    }

    private static double Clamp01(double value) =>
        double.IsNaN(value) ? 0d : Math.Clamp(value, 0d, 1d);

    private static byte ToByte(double value) =>
        (byte)Math.Clamp((int)Math.Round(Clamp01(value) * 255d, MidpointRounding.AwayFromZero), 0, 255);
}

/// <summary>Hue is degrees; saturation and lightness are in [0, 1].</summary>
public readonly record struct HslColor(double Hue, double Saturation, double Lightness);
