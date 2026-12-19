using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PPS.PdfEngine;

namespace PPS.Tests;

public class PdfDocumentSessionTests
{
    [Fact]
    public void OpensAndRendersASinglePagePdf()
    {
        var path = CreateTemporaryPdf();

        try
        {
            using var session = new PdfDocumentSession(path);

            Assert.Equal(1, session.PageCount);

            var page = session.RenderPage(1);

            Assert.Equal(1, page.PageNumber);
            Assert.True(page.PixelWidth > 0);
            Assert.True(page.PixelHeight > 0);
            Assert.True(page.Stride >= page.PixelWidth * 4);
            Assert.NotEmpty(page.BgraPixels);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExtractsEmbeddedTextAndCharacterBoundsThroughPdfium()
    {
        var path = CreateTemporaryPdf();

        try
        {
            using var session = new PdfDocumentSession(path);

            var extracted = session.GetPageText(1);
            var characters = session.GetPageCharacters(1);

            Assert.Contains("PPS PDF Engine Test", extracted);
            Assert.Contains(characters, character => character.Value == 'P');
            Assert.All(characters, character =>
            {
                Assert.True(character.Right >= character.Left);
                Assert.True(character.Bottom >= character.Top);
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IncreasingZoomProducesHigherResolutionPage()
    {
        var path = CreateTemporaryPdf();

        try
        {
            using var session = new PdfDocumentSession(path);

            var normalPage = session.RenderPage(1);
            session.SetZoom(1.5);
            var zoomedPage = session.RenderPage(1);

            Assert.True(zoomedPage.PixelWidth > normalPage.PixelWidth);
            Assert.True(zoomedPage.PixelHeight > normalPage.PixelHeight);
            Assert.Equal(1.5, session.Zoom, 2);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HighDpiRenderingKeepsLogicalPageSizeWhileIncreasingRasterResolution()
    {
        var path = CreateTemporaryPdf();

        try
        {
            using var session = new PdfDocumentSession(path);
            var normalLogicalSize = session.GetPageDimensions(1, applyRotation: false);
            var normalPage = session.RenderPage(1);

            session.SetRenderDpi(192.0);

            var highDpiLogicalSize = session.GetPageDimensions(1, applyRotation: false);
            var highDpiPage = session.RenderPage(1);

            Assert.Equal(normalLogicalSize.Width, highDpiLogicalSize.Width);
            Assert.Equal(normalLogicalSize.Height, highDpiLogicalSize.Height);
            Assert.InRange(highDpiPage.PixelWidth / (double)normalPage.PixelWidth, 1.95, 2.05);
            Assert.InRange(highDpiPage.PixelHeight / (double)normalPage.PixelHeight, 1.95, 2.05);
            Assert.Equal(normalLogicalSize.Width, highDpiPage.LayoutWidthDip, 0);
            Assert.Equal(normalLogicalSize.Height, highDpiPage.LayoutHeightDip, 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string CreateTemporaryPdf()
    {
        const string pageContent = "BT /F1 18 Tf 40 320 Td (PPS PDF Engine Test) Tj ET\n";

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(pageContent)} >>\nstream\n{pageContent}endstream"
        };

        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();

        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(builder.ToString()));
            builder.Append($"{index + 1} 0 obj\n");
            builder.Append(objects[index]);
            builder.Append("\nendobj\n");
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(builder.ToString());
        builder.Append($"xref\n0 {objects.Length + 1}\n");
        builder.Append("0000000000 65535 f \n");

        foreach (var offset in offsets)
            builder.Append($"{offset:0000000000} 00000 n \n");

        builder.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\n");
        builder.Append($"startxref\n{xrefOffset}\n%%EOF\n");

        var path = Path.Combine(Path.GetTempPath(), $"pps-pdf-engine-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(builder.ToString()));
        return path;
    }
}
