namespace PPS.PdfEngine;

/// <summary>A PDF outline/bookmark node. PageNumber is one-based; zero means no local destination.</summary>
public sealed record PdfOutlineEntry(
    string Title,
    int PageNumber,
    IReadOnlyList<PdfOutlineEntry> Children);

/// <summary>A clickable PDF link region, using page-relative PDF points measured from the top-left.</summary>
public sealed record PdfPageLink(
    double X,
    double Y,
    double Width,
    double Height,
    string? ExternalUri,
    int? DestinationPage);

public sealed record PdfNavigationMetadata(
    IReadOnlyList<PdfOutlineEntry> Outlines,
    IReadOnlyDictionary<int, IReadOnlyList<PdfPageLink>> LinksByPage);

/// <summary>A text-search occurrence with one or more highlight regions in PDF points.</summary>
public sealed record PdfTextSearchRegion(double X, double Y, double Width, double Height);

public sealed record PdfTextSearchMatch(
    int PageNumber,
    string Text,
    IReadOnlyList<PdfTextSearchRegion> Regions);
