using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PPS.PdfEngine;

/// <summary>
/// A single OCR word with a bounding rectangle normalised to the unrotated
/// PDF page coordinate space. Each coordinate is in the inclusive 0..1 range.
/// </summary>
public sealed record PdfSearchableWord(
    string Text,
    double Left,
    double Top,
    double Width,
    double Height);

/// <summary>
/// OCR words belonging to one one-based PDF page. Rotation is a clockwise
/// page-rotation delta relative to the source PDF.
/// </summary>
public sealed record PdfSearchablePageText(
    int PageNumber,
    IReadOnlyList<PdfSearchableWord> Words,
    int RotationDegrees = 0);

/// <summary>
/// Adds an invisible selectable text layer to scanned pages using PDFsharp.
/// Text is drawn with a zero-alpha graphics state, preserving the scanned
/// appearance while keeping glyphs in the page content stream for Ctrl+F and
/// text selection in PDF readers.
/// </summary>
public static class PdfSearchablePdfWriter
{
    public static void SaveCopy(
        string inputPath,
        string outputPath,
        IReadOnlyCollection<PdfSearchablePageText> searchablePages,
        string? password = null)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            throw new ArgumentException("An input PDF path is required.", nameof(inputPath));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output PDF path is required.", nameof(outputPath));
        if (!File.Exists(inputPath))
            throw new FileNotFoundException("The source PDF could not be found.", inputPath);

        ArgumentNullException.ThrowIfNull(searchablePages);

        // PDFsharp's Core build disables platform font lookup by default.
        // This application targets Windows 11; opt into the supported Windows
        // font resolver before opening documents or creating the first XFont.
        // The setter accepts repeated calls with the same value, which keeps
        // concurrent OCR export operations safe under PDFsharp's own lock.
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Searchable PDF export requires the Windows system font resolver. Run PPS on Windows.");
        }

        GlobalFontSettings.UseWindowsFontsUnderWindows = true;

        var sourceFullPath = Path.GetFullPath(inputPath);
        var destinationFullPath = Path.GetFullPath(outputPath);
        if (string.Equals(sourceFullPath, destinationFullPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Searchable PDF export always creates a copy. Choose a different destination from the source PDF.");
        }

        var pages = searchablePages.ToArray();
        var duplicatePage = pages.GroupBy(page => page.PageNumber).FirstOrDefault(group => group.Count() > 1);
        if (duplicatePage is not null)
            throw new ArgumentException($"OCR data contains page {duplicatePage.Key} more than once.", nameof(searchablePages));

        var outputDirectory = Path.GetDirectoryName(destinationFullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new IOException("The destination folder could not be determined.");

        Directory.CreateDirectory(outputDirectory);
        var temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileNameWithoutExtension(destinationFullPath)}.{Guid.NewGuid():N}.pps-tmp.pdf");

        try
        {
            // File.ReadAllBytes closes the input file handle before PDFsharp opens it.
            // The source stream remains alive only for the imported document lifetime.
            var inputBytes = File.ReadAllBytes(sourceFullPath);
            using (var inputStream = new MemoryStream(inputBytes, writable: false))
            using (var input = password is null
                       ? PdfReader.Open(inputStream, PdfDocumentOpenMode.Import)
                       : PdfReader.Open(inputStream, password, PdfDocumentOpenMode.Import))
            using (var output = new PdfDocument())
            {
                for (var index = 0; index < input.Pages.Count; index++)
                    output.AddPage(input.Pages[index]);

                foreach (var pageText in pages)
                {
                    if (pageText.PageNumber < 1 || pageText.PageNumber > output.Pages.Count)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(searchablePages),
                            $"OCR data refers to page {pageText.PageNumber}, but the source has {output.Pages.Count} page(s).");
                    }

                    if (pageText.RotationDegrees % 90 != 0)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(searchablePages),
                            $"Page {pageText.PageNumber} has an invalid rotation delta.");
                    }

                    var page = output.Pages[pageText.PageNumber - 1];
                    page.Rotate = NormalizeRotation(page.Rotate + pageText.RotationDegrees);

                    if (pageText.Words.Count == 0)
                        continue;

                    output.SetRequiredVersion(14);
                    using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);

                    // Alpha zero produces an invisible text graphics state while
                    // leaving real text-showing operators in the page content stream.
                    var invisibleBrush = new XSolidBrush(XColor.FromArgb(0x00000000));
                    var pageWidth = page.Width.Point;
                    var pageHeight = page.Height.Point;
                    var fontsBySize = new Dictionary<double, XFont>();

                    foreach (var word in pageText.Words)
                    {
                        if (string.IsNullOrWhiteSpace(word.Text))
                            continue;

                        ValidateNormalizedBounds(word);

                        var left = word.Left * pageWidth;
                        var top = word.Top * pageHeight;
                        var width = word.Width * pageWidth;
                        var height = word.Height * pageHeight;
                        if (width < 0.1 || height < 0.1)
                            continue;

                        var fontSize = Math.Clamp(Math.Round(height * 0.92 * 4.0) / 4.0, 3.0, 72.0);
                        if (!fontsBySize.TryGetValue(fontSize, out var font))
                        {
                            font = new XFont("Arial", fontSize, XFontStyleEx.Regular);
                            fontsBySize.Add(fontSize, font);
                        }
                        var measured = graphics.MeasureString(word.Text, font);
                        var horizontalScale = measured.Width > 0.1
                            ? Math.Clamp(width / measured.Width, 0.25, 4.0)
                            : 1.0;

                        // OCR boxes use a top-left origin; XGraphics uses the
                        // same logical page origin. Scale each glyph run into its
                        // OCR word width without painting visible pixels.
                        var state = graphics.Save();
                        try
                        {
                            graphics.TranslateTransform(left, top + height * 0.88);
                            graphics.ScaleTransform(horizontalScale, 1.0);
                            graphics.DrawString(word.Text, font, invisibleBrush, 0, 0);
                        }
                        finally
                        {
                            graphics.Restore(state);
                        }
                    }
                }

                output.Save(temporaryPath);
            }

            // All PDFsharp document and stream handles are closed before replacement.
            File.Move(temporaryPath, destinationFullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Best-effort cleanup. The original source file is never modified.
            }
        }
    }

    private static void ValidateNormalizedBounds(PdfSearchableWord word)
    {
        if (!double.IsFinite(word.Left) ||
            !double.IsFinite(word.Top) ||
            !double.IsFinite(word.Width) ||
            !double.IsFinite(word.Height) ||
            word.Left < 0 ||
            word.Top < 0 ||
            word.Width < 0 ||
            word.Height < 0 ||
            word.Left > 1 ||
            word.Top > 1 ||
            word.Left + word.Width > 1.0001 ||
            word.Top + word.Height > 1.0001)
        {
            throw new ArgumentOutOfRangeException(
                nameof(word),
                "OCR word bounds must be finite normalised page coordinates between 0 and 1.");
        }
    }

    private static int NormalizeRotation(int rotation)
    {
        rotation %= 360;
        return rotation < 0 ? rotation + 360 : rotation;
    }
}
