namespace PPS.PdfEngine;

/// <summary>
/// Immutable metadata and pixel buffer for a rendered PDF page.
/// Pixels are 32-bit BGRA, as returned by PDFium through Docnet.Core.
/// </summary>
public sealed record PdfRenderedPage(
    int PageNumber,
    int PixelWidth,
    int PixelHeight,
    int Stride,
    byte[] BgraPixels);
