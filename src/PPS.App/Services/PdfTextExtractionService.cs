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
                    var ocrZoom = OcrDpi / PdfiumBaseDpi;
                    if (Math.Abs(ocrSession.Zoom - ocrZoom) > 0.001)
                        ocrSession.SetZoom(ocrZoom);

                    progress?.Report(new PdfTextExtractionProgress(
                        index, pageNumbers.Count, pageNumber, $"Rendering page {pageNumber} at 300 DPI for offline OCR"));

                    var renderedPage = ocrSession.RenderPage(pageNumber);
                    using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                        CryptographicBuffer.CreateFromByteArray(renderedPage.BgraPixels),
                        BitmapPixelFormat.Bgra8,
                        renderedPage.PixelWidth,
                        renderedPage.PixelHeight,
                        BitmapAlphaMode.Premultiplied);

                    cancellationToken.ThrowIfCancellationRequested();
                    var ocrResult = await ocrEngine.RecognizeAsync(softwareBitmap);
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

    private static bool ContainsUsefulSelectableText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var visibleCharacters = text.Count(character => !char.IsWhiteSpace(character));
        if (visibleCharacters < 18)
            return false;

        var readableCharacters = text.Count(character =>
            !char.IsControl(character) && character != '\uFFFD');

        return readableCharacters / (double)Math.Max(1, text.Length) >= 0.82;
    }
}
