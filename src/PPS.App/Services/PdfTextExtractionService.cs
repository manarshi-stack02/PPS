using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PPS.PdfEngine;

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
/// Combines PDFium's native selectable-text extraction with Windows.Media.Ocr.
/// The overload accepting an existing session reuses the document's accepted
/// password and avoids opening a second reader over the same source file.
/// </summary>
public sealed class PdfTextExtractionService
{
    private readonly WindowsOcrService _windowsOcrService;

    public PdfTextExtractionService()
        : this(new WindowsOcrService())
    {
    }

    public PdfTextExtractionService(WindowsOcrService windowsOcrService)
    {
        _windowsOcrService = windowsOcrService ?? throw new ArgumentNullException(nameof(windowsOcrService));
    }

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

        using var session = await Task.Run(
            () => new PdfDocumentSession(pdfPath),
            cancellationToken).ConfigureAwait(false);
        return await ExtractPagesAsync(
            session,
            pageNumbers,
            forceOcr,
            progress,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<PdfTextExtractionResult> ExtractPagesAsync(
        PdfDocumentSession session,
        IReadOnlyList<int> pageNumbers,
        bool forceOcr,
        IProgress<PdfTextExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pageNumbers);

        if (pageNumbers.Count == 0)
            throw new ArgumentException("Select at least one PDF page.", nameof(pageNumbers));

        var scanResult = await Task.Run(() =>
        {
            var seen = new HashSet<int>();
            var nativeText = new Dictionary<int, string>();
            var pagesNeedingOcr = new List<int>();

            for (var index = 0; index < pageNumbers.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pageNumber = pageNumbers[index];

                if (pageNumber < 1 || pageNumber > session.PageCount)
                    throw new ArgumentOutOfRangeException(nameof(pageNumbers),
                        $"Page {pageNumber} is outside the PDF page range.");
                if (!seen.Add(pageNumber))
                    throw new ArgumentException($"Page {pageNumber} appears more than once.", nameof(pageNumbers));

                var pageText = string.Empty;
                if (!forceOcr)
                {
                    try
                    {
                        pageText = session.GetPageText(pageNumber);
                    }
                    catch
                    {
                        // Broken embedded text should not prevent a clean OCR attempt.
                    }
                }

                if (forceOcr || !ContainsUsefulSelectableText(pageText))
                    pagesNeedingOcr.Add(pageNumber);
                else
                    nativeText[pageNumber] = pageText;

                progress?.Report(new PdfTextExtractionProgress(
                    forceOcr ? 0 : index + 1,
                    pageNumbers.Count,
                    pageNumber,
                    forceOcr ? $"Queued page {pageNumber} for offline OCR" :
                        nativeText.ContainsKey(pageNumber)
                            ? $"Embedded text found · page {pageNumber}"
                            : $"Scanned page detected · page {pageNumber}"));
            }

            return (NativeTextByPage: nativeText, OcrPageNumbers: pagesNeedingOcr);
        }, cancellationToken);

        var nativeTextByPage = scanResult.NativeTextByPage;
        var ocrPageNumbers = scanResult.OcrPageNumbers;

        var ocrTextByPage = new Dictionary<int, string>();
        if (ocrPageNumbers.Count > 0)
        {
            var ocrProgress = new Progress<(int currentPage, int totalPages)>(update =>
            {
                var pageNumber = ocrPageNumbers[update.currentPage - 1];
                progress?.Report(new PdfTextExtractionProgress(
                    nativeTextByPage.Count + update.currentPage,
                    pageNumbers.Count,
                    pageNumber,
                    $"Windows Offline OCR · page {pageNumber} ({update.currentPage}/{update.totalPages})"));
            });

            var ocrDocument = await _windowsOcrService.RecognizePagesAsync(
                session,
                ocrPageNumbers,
                ocrProgress,
                cancellationToken).ConfigureAwait(false);

            foreach (var page in ocrDocument.Pages)
                ocrTextByPage[page.PageNumber] = page.Text;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var output = new StringBuilder();
        var nativePages = 0;
        var ocrPages = 0;

        for (var index = 0; index < pageNumbers.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageNumber = pageNumbers[index];

            if (nativeTextByPage.TryGetValue(pageNumber, out var nativeText))
            {
                nativePages++;
                output.Append(nativeText.Trim());
            }
            else
            {
                ocrPages++;
                if (ocrTextByPage.TryGetValue(pageNumber, out var ocrText))
                    output.Append(ocrText.Trim());
            }

            if (index < pageNumbers.Count - 1)
                output.AppendLine().AppendLine($"--- Page {pageNumbers[index + 1]} ---");
        }

        progress?.Report(new PdfTextExtractionProgress(
            pageNumbers.Count,
            pageNumbers.Count,
            pageNumbers[^1],
            "Text extraction completed · Offline"));

        return new PdfTextExtractionResult(
            output.ToString(),
            nativePages,
            ocrPages,
            pageNumbers.Count);
    }

    /// <summary>
    /// Runs Windows on-device OCR against a caller-supplied cropped BGRA bitmap.
    /// </summary>
    public async Task<PdfTextExtractionResult> ExtractImageAreaAsync(
        byte[] bgraPixels,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        var result = await _windowsOcrService.RecognizeBitmapAsync(
            bgraPixels,
            width,
            height,
            cancellationToken).ConfigureAwait(false);

        return new PdfTextExtractionResult(
            result.Text,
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
                   category is UnicodeCategory.PrivateUse or
                       UnicodeCategory.Surrogate or
                       UnicodeCategory.OtherNotAssigned or
                       UnicodeCategory.Format;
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
        if (text.Any(char.IsWhiteSpace) && tokens.Count >= 8 && singleCharacterTokenRatio > 0.70)
            return false;

        var suspiciousSymbols = visible.Count(character =>
        {
            if (char.IsLetterOrDigit(character))
                return false;

            var category = char.GetUnicodeCategory(character);
            return category is UnicodeCategory.OtherSymbol or
                UnicodeCategory.PrivateUse or
                UnicodeCategory.Surrogate or
                UnicodeCategory.OtherNotAssigned;
        });

        return suspiciousSymbols / (double)visible.Length <= 0.08;
    }
}
