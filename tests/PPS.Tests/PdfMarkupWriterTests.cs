using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Linq;
using PdfSharp.Pdf.IO;
using PPS.PdfEngine;

namespace PPS.Tests;

public class PdfMarkupWriterTests
{
    [Fact]
    public void SavesHighlightPenAndCoverMarkupsIntoReadablePdf()
    {
        var sourcePath = CreateTemporaryPdf();
        var outputPath = Path.Combine(
            Path.GetTempPath(),
            $"pps-markup-output-{Guid.NewGuid():N}.pdf");

        try
        {
            var markups = new[]
            {
                new PdfMarkup(
                    1,
                    PdfMarkupKind.Highlight,
                    24,
                    35,
                    120,
                    18,
                    Array.Empty<PdfMarkupPoint>()),

                new PdfMarkup(
                    1,
                    PdfMarkupKind.Pen,
                    0,
                    0,
                    0,
                    0,
                    new[]
                    {
                        new PdfMarkupPoint(30, 80),
                        new PdfMarkupPoint(55, 95),
                        new PdfMarkupPoint(90, 82)
                    }),

                new PdfMarkup(
                    1,
                    PdfMarkupKind.Cover,
                    35,
                    130,
                    100,
                    32,
                    Array.Empty<PdfMarkupPoint>())
                {
                    Shape = PdfMarkupShape.Rectangle,
                    FillArgb = 0xFFFFF4CC,
                    BorderArgb = 0xFF234567,
                    BorderWidth = 2
                },

                new PdfMarkup(
                    1,
                    PdfMarkupKind.Cover,
                    145,
                    130,
                    60,
                    60,
                    Array.Empty<PdfMarkupPoint>())
                {
                    Shape = PdfMarkupShape.Circle,
                    FillArgb = 0xFFBDE7FF,
                    BorderArgb = 0xFF003366,
                    BorderWidth = 1.5
                },

                new PdfMarkup(
                    1,
                    PdfMarkupKind.Cover,
                    35,
                    180,
                    120,
                    44,
                    Array.Empty<PdfMarkupPoint>())
                {
                    Shape = PdfMarkupShape.RoundedRectangle,
                    FillArgb = 0xFFFFD7E7,
                    BorderArgb = 0xFF880044,
                    BorderWidth = 3
                },

                new PdfMarkup(
                    1,
                    PdfMarkupKind.Cover,
                    170,
                    180,
                    100,
                    44,
                    Array.Empty<PdfMarkupPoint>())
                {
                    Shape = PdfMarkupShape.Trapezium,
                    FillArgb = 0xFFDAF5D8,
                    BorderArgb = 0xFF246B36,
                    BorderWidth = 1
                },

                new PdfMarkup(
                    1,
                    PdfMarkupKind.CoverPen,
                    0,
                    0,
                    0,
                    0,
                    new[]
                    {
                        new PdfMarkupPoint(35, 250),
                        new PdfMarkupPoint(80, 235),
                        new PdfMarkupPoint(110, 270),
                        new PdfMarkupPoint(65, 295)
                    })
                {
                    Shape = PdfMarkupShape.Freehand,
                    FillArgb = 0xFFFFE0A8,
                    BorderArgb = 0xFF8B4513,
                    BorderWidth = 2
                }
            };

            PdfMarkupWriter.SaveWithMarkups(sourcePath, outputPath, markups);

            Assert.True(File.Exists(outputPath));
            Assert.True(new FileInfo(outputPath).Length > 0);

            using (var savedPdf = PdfReader.Open(outputPath, PdfDocumentOpenMode.ReadOnly))
                Assert.True(savedPdf.Version >= 14, "Transparent markups require PDF 1.4 or newer.");

            var pdfSource = Encoding.ASCII.GetString(File.ReadAllBytes(outputPath));
            Assert.Contains("/ExtGState", pdfSource);
            Assert.Contains("/ca", pdfSource);

            using var session = new PdfDocumentSession(outputPath);
            Assert.Equal(1, session.PageCount);

            var rendered = session.RenderPage(1);
            Assert.True(rendered.PixelWidth > 0);
            Assert.True(rendered.PixelHeight > 0);
            Assert.NotEmpty(rendered.BgraPixels);
        }
        finally
        {
            if (File.Exists(sourcePath))
                File.Delete(sourcePath);

            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Fact]
    public void OrdersHighlightsBelowPenAndCoverLayers()
    {
        var cover = new PdfMarkup(
            1, PdfMarkupKind.Cover, 0, 0, 20, 20,
            Array.Empty<PdfMarkupPoint>());
        var highlight = new PdfMarkup(
            1, PdfMarkupKind.Highlight, 0, 0, 20, 20,
            Array.Empty<PdfMarkupPoint>())
        {
            FillArgb = 0x69FFE100
        };
        var pen = new PdfMarkup(
            1, PdfMarkupKind.Pen, 0, 0, 0, 0,
            new[] { new PdfMarkupPoint(1, 1), new PdfMarkupPoint(10, 10) });

        var ordered = PdfMarkupRenderOrder.Order(new[] { cover, highlight, pen }).ToArray();

        Assert.Same(highlight, ordered[0]);
        Assert.Same(pen, ordered[1]);
        Assert.Same(cover, ordered[2]);
    }

    private static string CreateTemporaryPdf()
    {
        const string pageContent = "BT /F1 18 Tf 40 320 Td (PPS PDF Markup Test) Tj ET\n";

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

        var path = Path.Combine(Path.GetTempPath(), $"pps-markup-input-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(builder.ToString()));
        return path;
    }
}
