using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PPS.PdfEngine;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using Windows.Globalization;

namespace PPS.App.Services;

/// <summary>
/// Normalised OCR word rectangle. Coordinates are page-relative fractions
/// (0..1) with a top-left origin, not screen pixels or WPF device-independent units.
/// </summary>
public sealed record PdfOcrWord(
    string Text,
    double Left,
    double Top,
    double Width,
    double Height);

public sealed record PdfOcrPageResult(
    int PageNumber,
    string Text,
    IReadOnlyList<PdfOcrWord> Words,
    int PixelWidth,
    int PixelHeight,
    double RenderDpi,
    double PageWidthPoints,
    double PageHeightPoints,
    int RotationDegrees);

public sealed record PdfOcrDocumentResult(
    string FullText,
    IReadOnlyList<PdfOcrPageResult> Pages,
    IReadOnlyList<string> RecognizerLanguages);

/// <summary>
/// Uses the built-in Windows.Media.Ocr recognizer only. PDF pages are rendered
/// through the caller's PDFium session at approximately 300 DPI, copied into a
/// premultiplied BGRA8 SoftwareBitmap, and recognised fully offline.
/// </summary>
public sealed class WindowsOcrService
{
    private const double TargetDpi = 300.0;
    private const double BaseDpi = 96.0;

    public IReadOnlyList<string> AvailableRecognizerLanguages =>
        OcrEngine.AvailableRecognizerLanguages
            .Select(language => language.LanguageTag)
            .OrderBy(language => language, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public OcrEngine CreateEngine()
    {
        var available = OcrEngine.AvailableRecognizerLanguages;

        // Honour the user's configured Windows OCR languages first.
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is not null)
            return engine;

        // Prefer an installed en-US recognizer when the profile languages are
        // unavailable; otherwise use the first installed on-device recognizer.
        try
        {
            // Explicitly try English (United States) as the documented fallback,
            // even when it is not among the current profile languages.
            engine = OcrEngine.TryCreateFromLanguage(new Language("en-US"));
        }
        catch (ArgumentException)
        {
            // Continue to the installed recognizer fallback below.
        }

        if (engine is null)
        {
            var firstInstalledLanguage = available.FirstOrDefault();
            if (firstInstalledLanguage is not null)
                engine = OcrEngine.TryCreateFromLanguage(firstInstalledLanguage);
        }

        if (engine is null)
        {
            var installed = available.Count == 0
                ? "No Windows OCR language pack is installed."
                : "Installed recognizers: " + string.Join(", ", available.Select(language => language.LanguageTag)) + ".";

            throw new NotSupportedException(
                "PPS could not start Windows Offline OCR. " + installed + " " +
                "Install an OCR language pack in Windows Settings > Time & language > Language & region > " +
                "Language options, then restart PPS. OCR is processed locally and does not use a cloud service.");
        }

        return engine;
    }

    public async Task<PdfOcrDocumentResult> RecognizePagesAsync(
        PdfDocumentSession session,
        IReadOnlyList<int> oneBasedPageNumbers,
        IProgress<(int currentPage, int totalPages)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(oneBasedPageNumbers);

        if (oneBasedPageNumbers.Count == 0)
            throw new ArgumentException("Select at least one PDF page for OCR.", nameof(oneBasedPageNumbers));

        var seen = new HashSet<int>();
        foreach (var pageNumber in oneBasedPageNumbers)
        {
            if (pageNumber < 1 || pageNumber > session.PageCount)
                throw new ArgumentOutOfRangeException(nameof(oneBasedPageNumbers),
                    $"Page {pageNumber} is outside the PDF page range.");
            if (!seen.Add(pageNumber))
                throw new ArgumentException($"Page {pageNumber} was selected more than once.", nameof(oneBasedPageNumbers));
        }

        var engine = CreateEngine();
        var results = new List<PdfOcrPageResult>(oneBasedPageNumbers.Count);

        for (var index = 0; index < oneBasedPageNumbers.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var pageNumber = oneBasedPageNumbers[index];
            var pageResult = await RecognizePageCoreAsync(
                session,
                engine,
                pageNumber,
                cancellationToken).ConfigureAwait(false);

            results.Add(pageResult);
            progress?.Report((index + 1, oneBasedPageNumbers.Count));
        }

        var fullText = string.Join(
            Environment.NewLine + Environment.NewLine,
            results.Select(page => $"--- Page {page.PageNumber} ---{Environment.NewLine}{page.Text}".TrimEnd()));

        return new PdfOcrDocumentResult(
            fullText,
            results,
            AvailableRecognizerLanguages);
    }

    public async Task<PdfOcrPageResult> RecognizePageAsync(
        PdfDocumentSession session,
        int oneBasedPageNumber,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (oneBasedPageNumber < 1 || oneBasedPageNumber > session.PageCount)
            throw new ArgumentOutOfRangeException(nameof(oneBasedPageNumber));

        var engine = CreateEngine();
        return await RecognizePageCoreAsync(
            session,
            engine,
            oneBasedPageNumber,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Recognises an existing tightly packed BGRA8 bitmap, for the reader's
    /// crop/area OCR workflow. The returned word boxes are normalised to the crop.
    /// </summary>
    public async Task<PdfOcrPageResult> RecognizeBitmapAsync(
        byte[] bgraPixels,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bgraPixels);
        ValidateBitmapBuffer(bgraPixels, width, height);

        var engine = CreateEngine();
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(bgraPixels),
            BitmapPixelFormat.Bgra8,
            width,
            height,
            BitmapAlphaMode.Premultiplied);

        cancellationToken.ThrowIfCancellationRequested();
        var result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return CreatePageResult(
            pageNumber: 1,
            result,
            width,
            height,
            effectiveDpi: TargetDpi,
            pageWidthPoints: 0,
            pageHeightPoints: 0,
            rotationDegrees: 0);
    }

    private static async Task<PdfOcrPageResult> RecognizePageCoreAsync(
        PdfDocumentSession session,
        OcrEngine engine,
        int pageNumber,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Page metrics and PDFium rendering are synchronous native operations.
        // Keep both off the WPF dispatcher so large or complex pages remain responsive.
        var renderData = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            // GetPageDimensions returns 96-DPI logical dimensions at the session's
            // current zoom. Divide out that zoom to recover the PDF point size.
            var currentDimensions = session.GetPageDimensions(pageNumber, applyRotation: false);
            var currentZoom = session.Zoom;
            var pageWidth = currentDimensions.Width * 72.0 / (BaseDpi * currentZoom);
            var pageHeight = currentDimensions.Height * 72.0 / (BaseDpi * currentZoom);

            if (!double.IsFinite(pageWidth) || !double.IsFinite(pageHeight) ||
                pageWidth <= 0 || pageHeight <= 0)
            {
                throw new InvalidDataException($"Page {pageNumber} has invalid PDF dimensions.");
            }

            var effective = Math.Min(
                TargetDpi,
                OcrEngine.MaxImageDimension * 72.0 / Math.Max(pageWidth, pageHeight));
            effective = Math.Max(BaseDpi * PdfDocumentSession.MinimumZoom, effective);
            var zoom = Math.Clamp(effective / BaseDpi,
                PdfDocumentSession.MinimumZoom,
                PdfDocumentSession.MaximumZoom);

            var page = session.RenderPageAtZoom(pageNumber, zoom, applyRotation: false);

            // Defensively downscale again if PDFium returns dimensions beyond the
            // OCR recognizer's limit because of crop boxes or rounding.
            if (page.PixelWidth > OcrEngine.MaxImageDimension ||
                page.PixelHeight > OcrEngine.MaxImageDimension)
            {
                var additionalScale = OcrEngine.MaxImageDimension /
                    (double)Math.Max(page.PixelWidth, page.PixelHeight);
                zoom = Math.Max(PdfDocumentSession.MinimumZoom, zoom * additionalScale);
                page = session.RenderPageAtZoom(pageNumber, zoom, applyRotation: false);
            }

            return (Rendered: page, PageWidthPoints: pageWidth, PageHeightPoints: pageHeight, RenderZoom: zoom);
        }, cancellationToken).ConfigureAwait(false);

        var rendered = renderData.Rendered;
        var pageWidthPoints = renderData.PageWidthPoints;
        var pageHeightPoints = renderData.PageHeightPoints;
        var renderZoom = renderData.RenderZoom;

        if (rendered.PixelWidth > OcrEngine.MaxImageDimension ||
            rendered.PixelHeight > OcrEngine.MaxImageDimension)
        {
            throw new InvalidOperationException(
                $"Page {pageNumber} is too large for Windows OCR even at the minimum supported render resolution.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // PDFium exposes a byte stride. Windows SoftwareBitmap expects a tightly
        // packed BGRA buffer when CreateCopyFromBuffer is used without a stride.
        var bytesPerRow = checked(rendered.PixelWidth * 4);
        var ocrPixels = rendered.BgraPixels;
        if (rendered.Stride != bytesPerRow)
        {
            if (rendered.Stride < bytesPerRow ||
                rendered.BgraPixels.Length < checked(rendered.Stride * rendered.PixelHeight))
            {
                throw new InvalidDataException($"Page {pageNumber} has an invalid BGRA stride.");
            }

            ocrPixels = new byte[checked(bytesPerRow * rendered.PixelHeight)];
            for (var row = 0; row < rendered.PixelHeight; row++)
            {
                Buffer.BlockCopy(
                    rendered.BgraPixels,
                    checked(row * rendered.Stride),
                    ocrPixels,
                    checked(row * bytesPerRow),
                    bytesPerRow);
            }
        }

        using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(ocrPixels),
            BitmapPixelFormat.Bgra8,
            rendered.PixelWidth,
            rendered.PixelHeight,
            BitmapAlphaMode.Premultiplied);

        var ocrResult = await engine
            .RecognizeAsync(softwareBitmap)
            .AsTask(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        var actualDpi = BaseDpi * renderZoom;
        return CreatePageResult(
            pageNumber,
            ocrResult,
            rendered.PixelWidth,
            rendered.PixelHeight,
            actualDpi,
            pageWidthPoints,
            pageHeightPoints,
            session.GetPageRotation(pageNumber));
    }

    private static PdfOcrPageResult CreatePageResult(
        int pageNumber,
        OcrResult result,
        int pixelWidth,
        int pixelHeight,
        double effectiveDpi,
        double pageWidthPoints,
        double pageHeightPoints,
        int rotationDegrees)
    {
        var lines = result.Lines.ToArray();
        var text = string.Join(
            Environment.NewLine,
            lines.Select(line => string.Join(" ", line.Words.Select(word => word.Text))));

        var words = lines
            .SelectMany(line => line.Words)
            .Where(word => !string.IsNullOrWhiteSpace(word.Text))
            .Select(word =>
            {
                var bounds = word.BoundingRect;
                var left = Math.Clamp(bounds.X / pixelWidth, 0.0, 1.0);
                var top = Math.Clamp(bounds.Y / pixelHeight, 0.0, 1.0);
                var right = Math.Clamp((bounds.X + bounds.Width) / pixelWidth, left, 1.0);
                var bottom = Math.Clamp((bounds.Y + bounds.Height) / pixelHeight, top, 1.0);

                return new PdfOcrWord(
                    word.Text,
                    left,
                    top,
                    right - left,
                    bottom - top);
            })
            .ToArray();

        return new PdfOcrPageResult(
            pageNumber,
            text,
            words,
            pixelWidth,
            pixelHeight,
            effectiveDpi,
            pageWidthPoints,
            pageHeightPoints,
            rotationDegrees);
    }

    private static void ValidateBitmapBuffer(byte[] bgraPixels, int width, int height)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "The selected image area is empty.");

        if (width > OcrEngine.MaxImageDimension || height > OcrEngine.MaxImageDimension)
            throw new ArgumentOutOfRangeException(nameof(width),
                $"The bitmap is larger than Windows OCR supports ({OcrEngine.MaxImageDimension:N0} pixels per side).");

        var expectedBytes = checked(width * height * 4);
        if (bgraPixels.Length != expectedBytes)
            throw new ArgumentException("The BGRA buffer length does not match its dimensions.", nameof(bgraPixels));
    }
}
