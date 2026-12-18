namespace PPS.PdfEngine;

public enum PdfMarkupKind
{
    Highlight,
    Pen,
    Cover,
    CoverPen
}

public enum PdfMarkupShape
{
    Rectangle,
    Square,
    RoundedRectangle,
    RoundedSquare,
    Circle,
    Trapezium,
    Freehand
}

public sealed record PdfMarkupPoint(double X, double Y);

/// <summary>
/// Coordinates are stored in PDF points (1/72 inch), measured from the
/// page's top-left corner. Visual colour and border attributes are saved
/// alongside each annotation so it can be re-rendered and written to PDF.
/// </summary>
public sealed record PdfMarkup(
    int PageNumber,
    PdfMarkupKind Kind,
    double X,
    double Y,
    double Width,
    double Height,
    IReadOnlyList<PdfMarkupPoint> Points)
{
    /// <summary>ARGB fill colour. Highlight alpha is stored in this value.</summary>
    public uint FillArgb { get; init; } = 0x69FFE100;

    /// <summary>ARGB outline colour.</summary>
    public uint BorderArgb { get; init; } = 0xFF000000;

    /// <summary>Outline thickness in PDF points. Zero means no border.</summary>
    public double BorderWidth { get; init; }

    /// <summary>Cover geometry; ignored for highlight and pen marks.</summary>
    public PdfMarkupShape Shape { get; init; } = PdfMarkupShape.Rectangle;

    /// <summary>Pen line width in PDF points.</summary>
    public double PenWidth { get; init; } = 2.4;
}
