using System;

namespace PPS.PdfEngine;

/// <summary>
/// Calculates page-fit zoom from PDFium dimensions measured at the session's current zoom.
/// All dimensions are WPF device-independent pixels, not raster pixels.
/// </summary>
public static class PdfPageZoomCalculator
{
    public static double CalculateFitPageZoom(
        double currentZoom,
        int pageWidthAtCurrentZoom,
        int pageHeightAtCurrentZoom,
        double viewportWidth,
        double viewportHeight,
        double padding = 36.0)
    {
        if (!double.IsFinite(currentZoom) || currentZoom <= 0)
            throw new ArgumentOutOfRangeException(nameof(currentZoom));

        if (pageWidthAtCurrentZoom <= 0)
            throw new ArgumentOutOfRangeException(nameof(pageWidthAtCurrentZoom));

        if (pageHeightAtCurrentZoom <= 0)
            throw new ArgumentOutOfRangeException(nameof(pageHeightAtCurrentZoom));

        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportWidth));

        if (!double.IsFinite(viewportHeight) || viewportHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportHeight));

        if (!double.IsFinite(padding) || padding < 0)
            throw new ArgumentOutOfRangeException(nameof(padding));

        // Docnet returns page dimensions at the current zoom. Convert them back
        // to their 100%-zoom logical size before calculating the target zoom.
        var pageWidthAt100Percent = pageWidthAtCurrentZoom / currentZoom;
        var pageHeightAt100Percent = pageHeightAtCurrentZoom / currentZoom;
        var availableWidth = Math.Max(1.0, viewportWidth - padding);
        var availableHeight = Math.Max(1.0, viewportHeight - padding);

        var widthFit = availableWidth / pageWidthAt100Percent;
        var heightFit = availableHeight / pageHeightAt100Percent;
        var targetZoom = Math.Min(widthFit, heightFit);

        return Math.Clamp(
            targetZoom,
            PdfDocumentSession.MinimumZoom,
            PdfDocumentSession.MaximumZoom);
    }

    public static double CalculateFitWidthZoom(
        double currentZoom,
        int pageWidthAtCurrentZoom,
        double viewportWidth,
        double padding = 36.0)
    {
        if (!double.IsFinite(currentZoom) || currentZoom <= 0)
            throw new ArgumentOutOfRangeException(nameof(currentZoom));

        if (pageWidthAtCurrentZoom <= 0)
            throw new ArgumentOutOfRangeException(nameof(pageWidthAtCurrentZoom));

        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportWidth));

        if (!double.IsFinite(padding) || padding < 0)
            throw new ArgumentOutOfRangeException(nameof(padding));

        var pageWidthAt100Percent = pageWidthAtCurrentZoom / currentZoom;
        var availableWidth = Math.Max(1.0, viewportWidth - padding);
        var targetZoom = availableWidth / pageWidthAt100Percent;

        return Math.Clamp(
            targetZoom,
            PdfDocumentSession.MinimumZoom,
            PdfDocumentSession.MaximumZoom);
    }
}
