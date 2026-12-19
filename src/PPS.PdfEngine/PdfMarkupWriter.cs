using System;
using System.IO;
using System.Linq;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;

namespace PPS.PdfEngine;

/// <summary>
/// Writes visual marks into a PDF page content stream.
/// Cover and CoverPen are opaque overlays, not secure redaction.
/// </summary>
public static class PdfMarkupWriter
{
    public static void SaveWithMarkups(
        string sourcePath,
        string outputPath,
        IReadOnlyCollection<PdfMarkup> markups,
        string? password = null,
        IReadOnlyDictionary<string, string>? formValues = null)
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

        using var document = password is null
            ? PdfReader.Open(sourceFullPath, PdfDocumentOpenMode.Modify)
            : PdfReader.Open(sourceFullPath, password, PdfDocumentOpenMode.Modify);

        // Update form field values before adding visual markup. Widget annotations
        // remain in the original page /Annots collections.
        PdfFormMetadataService.ApplyValues(document, formValues);

        // PDF 1.4 introduced the /ExtGState alpha constants (/ca and /CA).
        // PDFsharp only writes transparency graphics states when the document
        // version supports them; older source PDFs otherwise make highlights opaque.
        var usesTransparency = markups.Any(markup =>
            (byte)(markup.FillArgb >> 24) < byte.MaxValue ||
            (byte)(markup.BorderArgb >> 24) < byte.MaxValue);
        if (usesTransparency)
            document.SetRequiredVersion(14);

        foreach (var pageGroup in markups.GroupBy(markup => markup.PageNumber))
        {
            if (pageGroup.Key < 1 || pageGroup.Key > document.Pages.Count)
                throw new ArgumentOutOfRangeException(nameof(markups), $"Markup refers to page {pageGroup.Key}, but the document has {document.Pages.Count} pages.");

            var page = document.Pages[pageGroup.Key - 1];

            using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);

            foreach (var markup in PdfMarkupRenderOrder.Order(pageGroup))
            {
                var fill = new XSolidBrush(XColor.FromArgb(markup.FillArgb));
                var hasBorder = markup.BorderWidth > 0.001;
                XPen? border = hasBorder
                    ? new XPen(XColor.FromArgb(markup.BorderArgb), markup.BorderWidth)
                    : null;

                if (markup.Kind == PdfMarkupKind.Pen)
                {
                    var points = markup.Points
                        .Select(point => new XPoint(point.X, point.Y))
                        .ToArray();

                    if (points.Length >= 2)
                    {
                        var pen = new XPen(XColor.FromArgb(markup.BorderArgb), markup.PenWidth);
                        graphics.DrawLines(pen, points);
                    }
                    else if (points.Length == 1)
                    {
                        var brush = new XSolidBrush(XColor.FromArgb(markup.BorderArgb));
                        var radius = Math.Max(0.5, markup.PenWidth / 2);
                        graphics.DrawEllipse(brush, points[0].X - radius, points[0].Y - radius, radius * 2, radius * 2);
                    }

                    continue;
                }

                if (markup.Kind == PdfMarkupKind.CoverPen)
                {
                    var freehandPoints = markup.Points
                        .Select(point => new XPoint(point.X, point.Y))
                        .ToArray();

                    if (freehandPoints.Length >= 3)
                        graphics.DrawPolygon(border, fill, freehandPoints, XFillMode.Winding);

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
                    graphics.DrawRectangle(fill, x, y, width, height);
                    continue;
                }

                DrawCoverShape(graphics, markup, x, y, width, height, fill, border);
            }
        }

        document.Save(outputFullPath);
    }

    private static void DrawCoverShape(
        XGraphics graphics,
        PdfMarkup markup,
        double x,
        double y,
        double width,
        double height,
        XBrush fill,
        XPen? border)
    {
        switch (markup.Shape)
        {
            case PdfMarkupShape.Circle:
                graphics.DrawEllipse(border, fill, x, y, width, height);
                break;

            case PdfMarkupShape.RoundedRectangle:
            case PdfMarkupShape.RoundedSquare:
                graphics.DrawRoundedRectangle(border, fill, x, y, width, height, 14, 14);
                break;

            case PdfMarkupShape.Trapezium:
                var inset = width * 0.20;
                XPoint[] trapezium =
                [
                    new XPoint(x + inset, y),
                    new XPoint(x + width - inset, y),
                    new XPoint(x + width, y + height),
                    new XPoint(x, y + height)
                ];
                graphics.DrawPolygon(border, fill, trapezium, XFillMode.Winding);
                break;

            case PdfMarkupShape.Square:
            case PdfMarkupShape.Rectangle:
            default:
                graphics.DrawRectangle(border, fill, x, y, width, height);
                break;
        }
    }
}
