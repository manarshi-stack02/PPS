using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PPS.PdfEngine;

namespace PPS.App.Services;

public sealed partial class PdfProfessionalToolsService
{
    private const int MaximumRedactionTerms = 30;
    private const int MaximumRedactionTermLength = 120;
    private const int MaximumSearchMatchesPerTerm = 10000;

    /// <summary>
    /// JPEG-rasterizes every page at the requested DPI. Text, vectors, forms,
    /// annotations, layers and existing signatures are flattened into page images.
    /// </summary>
    public int CompressPdf(
        string sourcePath,
        string outputPath,
        int dpi,
        int jpegQuality,
        IProgress<PdfProfessionalToolProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var source = ValidateInput(sourcePath);
        var destination = ValidateOutput(source, outputPath);
        ValidateRasterSettings(dpi, jpegQuality);
        var metadata = ReadMetadata(source);
        using var session = new PdfDocumentSession(source, renderDpi: dpi);
        using var output = new PdfDocument();
        var embeddedImages = new List<XImage>();
        var embeddedImageStreams = new List<MemoryStream>();
        ApplyMetadata(output.Info, metadata);

        try
        {
            for (var pageNumber = 1; pageNumber <= session.PageCount; pageNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rendered = session.RenderPage(pageNumber, applyRotation: false);
                var jpegBytes = EncodeJpeg(
                    rendered.BgraPixels, rendered.PixelWidth, rendered.PixelHeight, rendered.Stride, jpegQuality);
                embeddedImages.Add(AddRasterPage(output, jpegBytes, rendered.PixelWidth, rendered.PixelHeight, dpi, embeddedImageStreams));
                progress?.Report(new PdfProfessionalToolProgress(
                    pageNumber, session.PageCount, pageNumber,
                    "Compressing page " + pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            cancellationToken.ThrowIfCancellationRequested();
            SaveAtomically(output, destination);
            return session.PageCount;
        }
        finally
        {
            foreach (var image in embeddedImages)
                image.Dispose();
            foreach (var imageStream in embeddedImageStreams)
                imageStream.Dispose();
        }
    }

    /// <summary>
    /// Finds exact selectable-text occurrences, burns opaque black masks into
    /// lossless page images, then creates a fresh image-only PDF. Original text
    /// streams, annotations, forms, attachments, layers and signatures are not copied.
    /// Scanned-only image text is not searched.
    /// </summary>
    public int RedactSelectableText(
        string sourcePath,
        string outputPath,
        IReadOnlyCollection<string> searchTerms,
        int dpi,
        IProgress<PdfProfessionalToolProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(searchTerms);
        var source = ValidateInput(sourcePath);
        var destination = ValidateOutput(source, outputPath);
        if (dpi is < 144 or > 300)
            throw new ArgumentOutOfRangeException(nameof(dpi), "Redaction rendering DPI must be between 144 and 300.");

        var terms = searchTerms
            .Select(term => (term ?? string.Empty).Trim())
            .Where(term => term.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (terms.Length == 0)
            throw new ArgumentException("Enter at least one word or phrase to redact.", nameof(searchTerms));
        if (terms.Length > MaximumRedactionTerms)
            throw new ArgumentOutOfRangeException(nameof(searchTerms), "A maximum of 30 redaction terms is supported.");
        if (terms.Any(term => term.Length > MaximumRedactionTermLength))
            throw new ArgumentOutOfRangeException(nameof(searchTerms), "Each redaction term must be 120 characters or fewer.");
        if (terms.Any(term => term.Length < 2))
            throw new ArgumentException("Redaction terms must contain at least two characters.", nameof(searchTerms));

        var regionsByPage = new Dictionary<int, List<PdfTextSearchRegion>>();
        var matchCount = 0;
        using (var searchSession = new PdfDocumentSession(source))
        {
            foreach (var term in terms)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var matches = searchSession.SearchText(term, cancellationToken);
                if (matches.Count >= MaximumSearchMatchesPerTerm)
                    throw new InvalidOperationException(
                        "At least 10,000 matches were found for one term. No output was created because the search limit may have been reached; narrow the term or process a smaller document.");

                matchCount += matches.Count;
                foreach (var match in matches)
                {
                    if (!regionsByPage.TryGetValue(match.PageNumber, out var regions))
                    {
                        regions = [];
                        regionsByPage.Add(match.PageNumber, regions);
                    }
                    regions.AddRange(match.Regions);
                }
            }
        }

        if (matchCount == 0 || regionsByPage.Count == 0)
            throw new InvalidOperationException(
                "No selectable-text matches were found. Scanned-only text must first be OCR-processed; image-only text is not searched by this operation.");

        var safeMetadata = new PdfDocumentMetadata(
            Path.GetFileNameWithoutExtension(source) + " - Redacted Copy",
            string.Empty, string.Empty, string.Empty,
            "PPS - Personal PDF Studio", "PPS - Personal PDF Studio");
        using var renderSession = new PdfDocumentSession(source, renderDpi: dpi);
        using var output = new PdfDocument();
        var embeddedImages = new List<XImage>();
        var embeddedImageStreams = new List<MemoryStream>();
        ApplyMetadata(output.Info, safeMetadata);

        try
        {
            for (var pageNumber = 1; pageNumber <= renderSession.PageCount; pageNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rendered = renderSession.RenderPage(pageNumber, applyRotation: false);
                var pixels = rendered.BgraPixels.ToArray();

                if (regionsByPage.TryGetValue(pageNumber, out var regions))
                {
                    foreach (var region in regions)
                    {
                        var left = (int)Math.Floor((region.X - 2.0) * dpi / 72.0);
                        var top = (int)Math.Floor((region.Y - 2.0) * dpi / 72.0);
                        var right = (int)Math.Ceiling((region.X + region.Width + 2.0) * dpi / 72.0);
                        var bottom = (int)Math.Ceiling((region.Y + region.Height + 2.0) * dpi / 72.0);
                        left = Math.Clamp(left, 0, rendered.PixelWidth);
                        top = Math.Clamp(top, 0, rendered.PixelHeight);
                        right = Math.Clamp(right, 0, rendered.PixelWidth);
                        bottom = Math.Clamp(bottom, 0, rendered.PixelHeight);

                        for (var y = top; y < bottom; y++)
                        {
                            var rowOffset = checked(y * rendered.Stride);
                            for (var x = left; x < right; x++)
                            {
                                var offset = checked(rowOffset + x * 4);
                                pixels[offset] = 0;
                                pixels[offset + 1] = 0;
                                pixels[offset + 2] = 0;
                                pixels[offset + 3] = 255;
                            }
                        }
                    }
                }

                var pngBytes = EncodePng(pixels, rendered.PixelWidth, rendered.PixelHeight, rendered.Stride);
                embeddedImages.Add(AddRasterPage(output, pngBytes, rendered.PixelWidth, rendered.PixelHeight, dpi, embeddedImageStreams));
                progress?.Report(new PdfProfessionalToolProgress(
                    pageNumber, renderSession.PageCount, pageNumber,
                    "Sanitizing page " + pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            cancellationToken.ThrowIfCancellationRequested();
            SaveAtomically(output, destination);
            return matchCount;
        }
        finally
        {
            foreach (var image in embeddedImages)
                image.Dispose();
            foreach (var imageStream in embeddedImageStreams)
                imageStream.Dispose();
        }
    }

    private static byte[] EncodeJpeg(byte[] pixels, int width, int height, int stride, int quality)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static byte[] EncodePng(byte[] pixels, int width, int height, int stride)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static XImage AddRasterPage(
        PdfDocument output,
        byte[] imageBytes,
        int pixelWidth,
        int pixelHeight,
        int dpi,
        ICollection<MemoryStream> imageStreams)
    {
        var page = output.AddPage();
        page.Width = XUnit.FromPoint(pixelWidth * 72.0 / dpi);
        page.Height = XUnit.FromPoint(pixelHeight * 72.0 / dpi);

        var imageStream = new MemoryStream(imageBytes, writable: false);
        var image = XImage.FromStream(imageStream);
        try
        {
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
            imageStreams.Add(imageStream);
            return image;
        }
        catch
        {
            image.Dispose();
            imageStream.Dispose();
            throw;
        }
    }

    private static void ValidateRasterSettings(int dpi, int quality)
    {
        if (dpi is < 96 or > 300)
            throw new ArgumentOutOfRangeException(nameof(dpi), "Compression DPI must be between 96 and 300.");
        if (quality is < 40 or > 100)
            throw new ArgumentOutOfRangeException(nameof(quality), "JPEG quality must be between 40 and 100.");
    }
}
