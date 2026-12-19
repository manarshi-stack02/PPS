using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PPS.PdfEngine;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace PPS.App.Services;

public sealed record PdfTextExtractionProgress(
    int CompletedPages,
    int TotalPages,
    int CurrentPage,
    string Stage);

public sealed record PdfTextExtractionResult(
    string Text,
    int NativePages,
    int OcrPages,
    int TotalPages);

/// <summary>
/// Fully offline two-stage PDF text extraction.
/// Fast path: PDFium embedded text. Fallback: Windows on-device OCR using the
/// installed Windows OCR language packs. No page content is uploaded anywhere.
/// </summary>
public sealed class PdfTextExtractionService
{
    private const double OcrDpi = 300.0;
    private const double PdfiumBaseDpi = 96.0;

    public async Task<PdfTextExtractionResult> ExtractPagesAsync(
        string pdfPath,
        IReadOnlyList<int> pageNumbers,
        bool forceOcr,
        IProgress<PdfTextExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            throw new ArgumentException("A PDF file path is required.", nameof(pdfPath));
        if (!File.Exists(pdfPath))
            throw new FileNotFoundException("The selected PDF could not be found.", pdfPath);
        if (pageNumbers == null || pageNumbers.Count == 0)
            throw new ArgumentException("Select at least one PDF page.", nameof(pageNumbers));

        using var textSession = new PdfDocumentSession(pdfPath);
        foreach (var pageNumber in pageNumbers)
        {
            if (pageNumber < 1 || pageNumber > textSession.PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageNumbers),
                    $"Page {pageNumber} is outside the PDF page range.");
        }

        PdfDocumentSession? ocrSession = null;
        OcrEngine? ocrEngine = null;
        var output = new StringBuilder();
        var nativePages = 0;
        var ocrPages = 0;

        try
        {
            for (var index = 0; index < pageNumbers.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var pageNumber = pageNumbers[index];
                string extractedText = string.Empty;
                var useOcr = forceOcr;

                if (!forceOcr)
                {
                    try
                    {
                        extractedText = textSession.GetPageText(pageNumber);
                        useOcr = !ContainsUsefulSelectableText(extractedText);
                    }
                    catch
                    {
                        // Damaged or unsupported embedded text should not prevent
                        // a fresh OCR attempt on the rendered page.
                        useOcr = true;
                    }
                }

                if (useOcr)
                {
                    ocrEngine ??= OcrEngine.TryCreateFromUserProfileLanguages();
                    if (ocrEngine == null)
                    {
                        throw new NotSupportedException(
                            "Windows offline OCR is not available for the installed language packs. " +
                            "Install an OCR-capable language pack in Windows Settings > Time & language > Language & region, " +
                            "then restart PPS. This feature does not use cloud OCR.");
                    }

                    ocrSession ??= new PdfDocumentSession(pdfPath);

                    // Windows OCR has a maximum input dimension. Keep 300 DPI for
                    // ordinary pages, but scale exceptionally large paper sizes down
                    // just enough to fit the on-device recognizer's limit.
                    var baseDimensions = textSession.GetPageDimensions(pageNumber);
                    var requestedZoom = OcrDpi / PdfiumBaseDpi;
                    var requestedWidth = baseDimensions.Width * requestedZoom;
                    var requestedHeight = baseDimensions.Height * requestedZoom;
                    var largestRequestedDimension = Math.Max(requestedWidth, requestedHeight);
                    var maxOcrDimension = (double)OcrEngine.MaxImageDimension;
                    var actualZoom = largestRequestedDimension > maxOcrDimension
                        ? requestedZoom * (maxOcrDimension / largestRequestedDimension)
                        : requestedZoom;
                    actualZoom = Math.Max(PdfDocumentSession.MinimumZoom, actualZoom);

                    if (Math.Abs(ocrSession.Zoom - actualZoom) > 0.001)
                        ocrSession.SetZoom(actualZoom);

                    var effectiveDpi = PdfiumBaseDpi * actualZoom;
                    progress?.Report(new PdfTextExtractionProgress(
                        index, pageNumbers.Count, pageNumber,
                        $"Rendering page {pageNumber} at {effectiveDpi:0} DPI for offline OCR"));

                    var renderedPage = ocrSession.RenderPage(pageNumber);
                    using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                        CryptographicBuffer.CreateFromByteArray(renderedPage.BgraPixels),
                        BitmapPixelFormat.Bgra8,
                        renderedPage.PixelWidth,
                        renderedPage.PixelHeight,
                        BitmapAlphaMode.Premultiplied);

                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new PdfTextExtractionProgress(
                        index, pageNumbers.Count, pageNumber, $"Running Windows OCR · page {pageNumber}"));

                    // AsTask forwards cancellation to the underlying WinRT OCR
                    // operation, instead of only abandoning the awaiting caller.
                    var ocrResult = await ocrEngine
                        .RecognizeAsync(softwareBitmap)
                        .AsTask(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();

                    extractedText = string.Join(
                        Environment.NewLine,
                        ocrResult.Lines.Select(line =>
                            string.Join(" ", line.Words.Select(word => word.Text))));

                    ocrPages++;
                    progress?.Report(new PdfTextExtractionProgress(
                        index + 1, pageNumbers.Count, pageNumber, $"OCR completed · page {pageNumber}"));
                }
                else
                {
                    nativePages++;
                    progress?.Report(new PdfTextExtractionProgress(
                        index + 1, pageNumbers.Count, pageNumber, $"Embedded text extracted · page {pageNumber}"));
                }

                if (pageNumbers.Count > 1)
                    output.AppendLine().AppendLine($"--- Page {pageNumber} ---");

                output.Append(extractedText.Trim());
            }

            return new PdfTextExtractionResult(
                output.ToString(),
                nativePages,
                ocrPages,
                pageNumbers.Count);
        }
        finally
        {
            ocrSession?.Dispose();
        }
    }


    /// <summary>
    /// Runs Windows on-device OCR against a caller-supplied cropped BGRA bitmap.
    /// The caller is responsible for rendering the requested PDF region at 300 DPI.
    /// </summary>
    public async Task<PdfTextExtractionResult> ExtractImageAreaAsync(
        byte[] bgraPixels,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bgraPixels);

        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "The selected image area is empty.");

        var expectedBytes = checked(width * height * 4);
        if (bgraPixels.Length != expectedBytes)
            throw new ArgumentException("The cropped BGRA buffer length does not match its dimensions.", nameof(bgraPixels));

        if (width > OcrEngine.MaxImageDimension || height > OcrEngine.MaxImageDimension)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                $"The selected area is larger than Windows OCR supports ({OcrEngine.MaxImageDimension:N0} pixels per side). Select a smaller area.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var ocrEngine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (ocrEngine == null)
        {
            throw new NotSupportedException(
                "Windows offline OCR is not available for the installed language packs. " +
                "Install an OCR-capable language pack in Windows Settings > Time & language > Language & region, " +
                "then restart PPS. This feature does not use cloud OCR.");
        }

        using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(bgraPixels),
            BitmapPixelFormat.Bgra8,
            width,
            height,
            BitmapAlphaMode.Premultiplied);

        cancellationToken.ThrowIfCancellationRequested();
        var ocrResult = await ocrEngine
            .RecognizeAsync(softwareBitmap)
            .AsTask(cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        var text = string.Join(
            Environment.NewLine,
            ocrResult.Lines.Select(line =>
                string.Join(" ", line.Words.Select(word => word.Text))));

        return new PdfTextExtractionResult(
            text,
            NativePages: 0,
            OcrPages: 1,
            TotalPages: 1);
    }

    internal static bool ContainsUsefulSelectableText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var visible = text.Where(character => !char.IsWhiteSpace(character)).ToArray();
        if (visible.Length < 18)
            return false;

        if (visible.Any(character => character == '\uFFFD'))
            return false;

        var invalidCount = visible.Count(character =>
        {
            var category = char.GetUnicodeCategory(character);
            return char.IsControl(character) ||
                   category is System.Globalization.UnicodeCategory.PrivateUse or
                       System.Globalization.UnicodeCategory.Surrogate or
                       System.Globalization.UnicodeCategory.OtherNotAssigned or
                       System.Globalization.UnicodeCategory.Format;
        });
        if (invalidCount / (double)visible.Length > 0.01)
            return false;

        var lettersAndDigits = visible.Count(char.IsLetterOrDigit);
        if (lettersAndDigits / (double)visible.Length < 0.52)
            return false;

        var tokens = new List<int>();
        var currentTokenLength = 0;
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
                currentTokenLength++;
            else if (currentTokenLength > 0)
            {
                tokens.Add(currentTokenLength);
                currentTokenLength = 0;
            }
        }

        if (currentTokenLength > 0)
            tokens.Add(currentTokenLength);
        if (tokens.Count == 0)
            return false;

        // Broken font encodings commonly produce isolated single-character fragments.
        // Keep scripts that do not use spaces eligible for native text extraction.
        var singleCharacterTokenRatio =
            tokens.Count(length => length == 1) / (double)tokens.Count;
        if (text.Any(char.IsWhiteSpace) &&
            tokens.Count >= 8 &&
            singleCharacterTokenRatio > 0.70)
        {
            return false;
        }

        var suspiciousSymbols = visible.Count(character =>
        {
            if (char.IsLetterOrDigit(character))
                return false;

            var category = char.GetUnicodeCategory(character);
            return category is System.Globalization.UnicodeCategory.OtherSymbol or
                System.Globalization.UnicodeCategory.PrivateUse or
                System.Globalization.UnicodeCategory.Surrogate or
                System.Globalization.UnicodeCategory.OtherNotAssigned;
        });

        return suspiciousSymbols / (double)visible.Length <= 0.08;
    }
}
