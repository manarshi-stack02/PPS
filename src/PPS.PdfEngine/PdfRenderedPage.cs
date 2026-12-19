namespace PPS.PdfEngine;

/// <summary>
/// Immutable metadata and pixel buffer for a rendered PDF page.
/// Pixels are 32-bit BGRA. Raster dimensions may be larger than the WPF layout size.
/// </summary>
public sealed record PdfRenderedPage(
    int PageNumber,
    int PixelWidth,
    int PixelHeight,
    int Stride,
    byte[] BgraPixels,
    double? DisplayWidthDip = null,
    double? DisplayHeightDip = null)
{
    public double LayoutWidthDip => DisplayWidthDip ?? PixelWidth;
    public double LayoutHeightDip => DisplayHeightDip ?? PixelHeight;
}
