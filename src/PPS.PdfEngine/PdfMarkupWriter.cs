using System;
using System.IO;
using System.Linq;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;

namespace PPS.PdfEngine;

/// <summary>
/// Writes flattened visual markups into a PDF page content stream.
/// A Cover is an opaque white overlay; it is NOT secure redaction.
/// </summary>
public static class PdfMarkupWriter
{
    public static void SaveWithMarkups(
        string sourcePath,
        string outputPath,
        IReadOnlyCollection<PdfMarkup> markups)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new ArgumentException("A source PDF path is required.", nameof(sourcePath));

        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output PDF path is required.", nameof(outputPath));

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The source PDF was not found.", sourcePath);

        var sourceFullPath = Path.GetFullPath(sourcePath);
        var outputFullPath = Path.GetFullPath(outputPath);

        if (string.Equals(sourceFullPath, outputFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Save to a temporary PDF path first; replace the source only after the PDF has been written successfully.");

        Directory.CreateDirectory(Path.GetDirectoryName(outputFullPath)!);

        using var document = PdfReader.Open(sourceFullPath, PdfDocumentOpenMode.Modify);

        foreach (var pageGroup in markups.GroupBy(markup => markup.PageNumber))
        {
            if (pageGroup.Key < 1 || pageGroup.Key > document.Pages.Count)
                throw new ArgumentOutOfRangeException(nameof(markups), $"Markup refers to page {pageGroup.Key}, but the document has {document.Pages.Count} pages.");

            var page = document.Pages[pageGroup.Key - 1];

            using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);

            foreach (var markup in pageGroup)
            {
                if (markup.Kind == PdfMarkupKind.Pen)
                {
                    var points = markup.Points
                        .Select(point => new XPoint(point.X, point.Y))
                        .ToArray();

                    if (points.Length >= 2)
                    {
                        var pen = new XPen(XColor.FromArgb(255, 220, 25, 45), 2.4);
                        graphics.DrawLines(pen, points);
                    }
                    else if (points.Length == 1)
                    {
                        var brush = new XSolidBrush(XColor.FromArgb(255, 220, 25, 45));
                        graphics.DrawEllipse(brush, points[0].X - 1.2, points[0].Y - 1.2, 2.4, 2.4);
                    }

                    continue;
                }

                var x = Math.Min(markup.X, markup.X + markup.Width);
                var y = Math.Min(markup.Y, markup.Y + markup.Height);
                var width = Math.Abs(markup.Width);
                var height = Math.Abs(markup.Height);

                if (width < 0.5 || height < 0.5)
                    continue;

                if (markup.Kind == PdfMarkupKind.Highlight)
                {
                    var brush = new XSolidBrush(XColor.FromArgb(105, 255, 225, 0));
                    graphics.DrawRectangle(brush, x, y, width, height);
                }
                else if (markup.Kind == PdfMarkupKind.Cover)
                {
                    // Visual cover patch only. The original text/image content remains underneath.
                    graphics.DrawRectangle(new XSolidBrush(XColors.White), x, y, width, height);
                    graphics.DrawRectangle(new XPen(XColor.FromArgb(255, 210, 210, 210), 0.45), x, y, width, height);
                }
            }
        }

        document.Save(outputFullPath);
    }
}
