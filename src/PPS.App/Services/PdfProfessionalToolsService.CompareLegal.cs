using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PPS.PdfEngine;

namespace PPS.App.Services;

public sealed partial class PdfProfessionalToolsService
{
    public PdfTextComparisonResult CompareText(
        string leftPath,
        string rightPath,
        CancellationToken cancellationToken = default)
    {
        var left = ValidateInput(leftPath);
        var right = ValidateInput(rightPath);
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose two different PDF files to compare.");

        var leftPages = ReadAllPageText(left, cancellationToken);
        var rightPages = ReadAllPageText(right, cancellationToken);
        var count = Math.Max(leftPages.Count, rightPages.Count);
        var changed = new List<PdfPageTextComparison>();

        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var leftText = index < leftPages.Count ? leftPages[index] : string.Empty;
            var rightText = index < rightPages.Count ? rightPages[index] : string.Empty;

            if (!string.Equals(NormalizeText(leftText), NormalizeText(rightText), StringComparison.Ordinal))
                changed.Add(new PdfPageTextComparison(index + 1, leftText, rightText));
        }

        return new PdfTextComparisonResult(leftPages.Count, rightPages.Count, changed);
    }

    /// <summary>
    /// Adds sequential Bates and page numbers, plus optional case and exhibit footer
    /// labels, to a new copy. This preserves searchable page text but invalidates
    /// prior digital signatures in the output.
    /// </summary>
    public int AddBatesNumbering(
        string sourcePath,
        string outputPath,
        string prefix,
        long startingNumber,
        int digits,
        string? matterLabel = null,
        string? footerText = null,
        CancellationToken cancellationToken = default)
    {
        var source = ValidateInput(sourcePath);
        var destination = ValidateOutput(source, outputPath);
        prefix = (prefix ?? string.Empty).Trim();
        matterLabel = (matterLabel ?? string.Empty).Trim();
        footerText = (footerText ?? string.Empty).Trim();

        if (prefix.Length > 40)
            throw new ArgumentOutOfRangeException(nameof(prefix), "The Bates prefix cannot exceed 40 characters.");
        if (startingNumber < 0)
            throw new ArgumentOutOfRangeException(nameof(startingNumber), "The starting Bates number cannot be negative.");
        if (digits is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(digits), "Bates numbering must use between 1 and 12 digits.");
        if (matterLabel.Length > 160 || footerText.Length > 200)
            throw new ArgumentOutOfRangeException(nameof(matterLabel), "Footer labels are too long.");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Legal PDF stamping requires Windows fonts.");

        GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        using var stream = new MemoryStream(File.ReadAllBytes(source), writable: false);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Modify);

        var count = document.Pages.Count;
        var number = startingNumber;
        var font = new XFont("Arial", 8.5, XFontStyleEx.Bold);
        var regularFont = new XFont("Arial", 7.5, XFontStyleEx.Regular);
        var brush = new XSolidBrush(XColor.FromArgb(35, 48, 68));
        var pen = new XPen(XColor.FromArgb(150, 160, 175), 0.6);

        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = document.Pages[index];
            var pageWidth = page.Width.Point;
            var pageHeight = page.Height.Point;
            var margin = Math.Clamp(pageWidth * 0.045, 24, 48);
            var footerY = pageHeight - Math.Clamp(pageHeight * 0.055, 32, 46);
            var bates = prefix + number.ToString(
                "D" + digits.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture);

            using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            graphics.DrawLine(pen, margin, footerY - 5, pageWidth - margin, footerY - 5);

            if (!string.IsNullOrWhiteSpace(matterLabel))
            {
                graphics.DrawString(
                    matterLabel, regularFont, brush,
                    new XRect(margin, footerY, pageWidth * 0.58, 14),
                    XStringFormats.CenterLeft);
            }

            graphics.DrawString(
                bates, font, brush,
                new XRect(margin, footerY, pageWidth - margin * 2, 14),
                XStringFormats.CenterRight);

            var secondLineY = footerY + 13;
            if (!string.IsNullOrWhiteSpace(footerText))
            {
                graphics.DrawString(
                    footerText, regularFont, brush,
                    new XRect(margin, secondLineY, pageWidth * 0.64, 12),
                    XStringFormats.CenterLeft);
            }

            var pageLabel = "Page " + (index + 1).ToString(CultureInfo.InvariantCulture) +
                            " of " + count.ToString(CultureInfo.InvariantCulture);
            graphics.DrawString(
                pageLabel, regularFont, brush,
                new XRect(margin, secondLineY, pageWidth - margin * 2, 12),
                XStringFormats.CenterRight);

            number = checked(number + 1);
        }

        cancellationToken.ThrowIfCancellationRequested();
        SaveAtomically(document, destination);
        return count;
    }

    private static IReadOnlyList<string> ReadAllPageText(string path, CancellationToken cancellationToken)
    {
        using var session = new PdfDocumentSession(path);
        var pages = new List<string>(session.PageCount);
        for (var pageNumber = 1; pageNumber <= session.PageCount; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pages.Add(session.GetPageText(pageNumber));
        }
        return pages;
    }

    private static string NormalizeText(string? text)
    {
        var normalized = (text ?? string.Empty).Normalize(NormalizationForm.FormKC);
        return Regex.Replace(normalized, @"\s+", " ").Trim();
    }
}
