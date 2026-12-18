namespace PPS.PdfEngine;

public enum PdfMarkupKind
{
    Highlight,
    Pen,
    Cover
}

public sealed record PdfMarkupPoint(double X, double Y);

/// <summary>
/// Coordinates are stored in PDF points (1/72 inch), measured from the
/// page's top-left corner. This keeps marks stable across viewer zoom levels.
/// </summary>
public sealed record PdfMarkup(
    int PageNumber,
    PdfMarkupKind Kind,
    double X,
    double Y,
    double Width,
    double Height,
    IReadOnlyList<PdfMarkupPoint> Points);
