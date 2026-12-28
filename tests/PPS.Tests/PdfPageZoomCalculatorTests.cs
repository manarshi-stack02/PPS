using PPS.PdfEngine;

namespace PPS.Tests;

public class PdfPageZoomCalculatorTests
{
    [Fact]
    public void FitPageZoomExpandsCustomFourByThreePageFromTwentyPercent()
    {
        // 1023.96 x 768 PDF-point page rendered at 20% is approximately
        // 273 x 205 WPF DIPs at 96 DPI.
        var zoom = PdfPageZoomCalculator.CalculateFitPageZoom(
            currentZoom: 0.20,
            pageWidthAtCurrentZoom: 273,
            pageHeightAtCurrentZoom: 205,
            viewportWidth: 1536,
            viewportHeight: 744);

        Assert.InRange(zoom, 0.68, 0.70);
    }

    [Fact]
    public void FitPageZoomReducesOversizedPortraitPage()
    {
        var zoom = PdfPageZoomCalculator.CalculateFitPageZoom(
            currentZoom: 1.0,
            pageWidthAtCurrentZoom: 1100,
            pageHeightAtCurrentZoom: 2200,
            viewportWidth: 1200,
            viewportHeight: 800);

        Assert.InRange(zoom, 0.34, 0.36);
    }

    [Fact]
    public void FitWidthZoomUsesPageWidthAndPreservesAspectRatio()
    {
        var zoom = PdfPageZoomCalculator.CalculateFitWidthZoom(
            currentZoom: 0.20,
            pageWidthAtCurrentZoom: 273,
            viewportWidth: 1536);

        Assert.InRange(zoom, 1.09, 1.11);
    }

    [Fact]
    public void FitPageZoomClampsToSupportedMinimumForExtremelyLargePages()
    {
        var zoom = PdfPageZoomCalculator.CalculateFitPageZoom(
            currentZoom: 1.0,
            pageWidthAtCurrentZoom: 1_000_000,
            pageHeightAtCurrentZoom: 1_000_000,
            viewportWidth: 1536,
            viewportHeight: 744);

        Assert.Equal(PdfDocumentSession.MinimumZoom, zoom);
    }
}
