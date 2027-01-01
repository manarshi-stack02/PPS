using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PPS.PdfEngine;

/// <summary>
/// Identifies a password-related failure while importing a PDF for page operations.
/// </summary>
public sealed class PdfPageOrganizerPasswordException : InvalidOperationException
{
    public string PdfPath { get; }

    public PdfPageOrganizerPasswordException(string pdfPath, Exception innerException)
        : base($"The PDF '{Path.GetFileName(pdfPath)}' is password-protected or the supplied password is incorrect.", innerException)
    {
        PdfPath = pdfPath;
    }
}

/// <summary>
/// Performs page-level PDF operations with PDFsharp. Input files are read into
/// memory and their file handles are closed before PDFsharp starts importing.
/// Every destination is written to a sibling temporary file and atomically
/// moved into place after PDFsharp has completed and disposed its output.
/// </summary>
public sealed class PdfPageOrganizerService
{
    /// <summary>
    /// Merges two or more PDFs in the supplied order. The optional password is
    /// applied to each input document; the merged output is written unencrypted.
    /// </summary>
    public Task MergeAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        string? password = null,
        IReadOnlyDictionary<string, string>? inputPasswords = null)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        if (inputPaths.Count < 2)
            throw new ArgumentException("Select at least two PDF files to merge.", nameof(inputPaths));

        ValidateOutputPath(outputPath);
        var paths = inputPaths.Select(ValidateInputPath).ToArray();

        return Task.Run(() =>
        {
            using var output = new PdfDocument();
            foreach (var path in paths)
            {
                var sourcePassword = inputPasswords is not null && inputPasswords.TryGetValue(path, out var specificPassword)
                    ? specificPassword
                    : password;
                using var input = OpenForImport(path, sourcePassword);
                for (var pageIndex = 0; pageIndex < input.Document.Pages.Count; pageIndex++)
                    output.AddPage(input.Document.Pages[pageIndex]);
            }

            EnsureHasPages(output, "The selected input files do not contain any pages.");
            SaveAtomically(output, outputPath);
        });
    }

    /// <summary>
    /// Extracts pages in the requested order. Page numbers are one-based.
    /// </summary>
    public Task ExtractPagesAsync(
        string inputPath,
        IEnumerable<int> oneBasedPageNumbers,
        string outputPath,
        string? password = null)
    {
        var sourcePath = ValidateInputPath(inputPath);
        ValidateOutputPath(outputPath);
        ArgumentNullException.ThrowIfNull(oneBasedPageNumbers);
        var requestedPages = oneBasedPageNumbers.ToArray();

        return Task.Run(() =>
        {
            using var input = OpenForImport(sourcePath, password);
            var pageNumbers = ValidatePageSelection(requestedPages, input.Document.Pages.Count, allowEmpty: false);
            using var output = new PdfDocument();
            foreach (var pageNumber in pageNumbers)
                output.AddPage(input.Document.Pages[pageNumber - 1]);

            SaveAtomically(output, outputPath);
        });
    }

    /// <summary>
    /// Splits a PDF into one file for each comma-separated range group.
    /// Examples: "1-3, 5, 7-9" creates three PDFs.
    /// </summary>
    public Task SplitByRangesAsync(
        string inputPath,
        string rangeExpression,
        string outputDirectory,
        string? password = null)
    {
        var sourcePath = ValidateInputPath(inputPath);
        if (string.IsNullOrWhiteSpace(rangeExpression))
            throw new ArgumentException("Enter one or more page ranges.", nameof(rangeExpression));
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new ArgumentException("An output folder is required.", nameof(outputDirectory));

        var outputFolder = Path.GetFullPath(outputDirectory);

        return Task.Run(() =>
        {
            using var input = OpenForImport(sourcePath, password);
            var groups = ParsePageRanges(rangeExpression, input.Document.Pages.Count);
            Directory.CreateDirectory(outputFolder);

            foreach (var group in groups)
            {
                using var output = new PdfDocument();
                foreach (var pageNumber in group)
                    output.AddPage(input.Document.Pages[pageNumber - 1]);

                var fileName = BuildRangeFileName(sourcePath, group);
                SaveAtomically(output, Path.Combine(outputFolder, fileName));
            }
        });
    }

    /// <summary>
    /// Applies clockwise rotation deltas to one-based page numbers.
    /// Only 90, 180 and 270 degrees are accepted. Existing PDF page rotation
    /// is retained and the requested delta is added to it.
    /// </summary>
    public Task RotatePagesAsync(
        string inputPath,
        IReadOnlyDictionary<int, int> pageRotationsDegrees,
        string outputPath,
        string? password = null)
    {
        var sourcePath = ValidateInputPath(inputPath);
        ValidateOutputPath(outputPath);
        ArgumentNullException.ThrowIfNull(pageRotationsDegrees);
        var rotations = pageRotationsDegrees.ToDictionary(pair => pair.Key, pair => pair.Value);

        foreach (var (pageNumber, degrees) in rotations)
        {
            if (pageNumber < 1)
                throw new ArgumentOutOfRangeException(nameof(pageRotationsDegrees), "Page numbers must be one-based and greater than zero.");
            if (degrees is not (90 or 180 or 270))
                throw new ArgumentOutOfRangeException(nameof(pageRotationsDegrees), "Rotation values must be 90, 180 or 270 degrees.");
        }

        return Task.Run(() =>
        {
            using var input = OpenForImport(sourcePath, password);
            using var output = new PdfDocument();
            CopyAllPages(input.Document, output);

            foreach (var (pageNumber, degrees) in rotations)
            {
                if (pageNumber > output.Pages.Count)
                    throw new ArgumentOutOfRangeException(nameof(pageRotationsDegrees),
                        $"Page {pageNumber} is outside the document page range (1-{output.Pages.Count}).");

                var page = output.Pages[pageNumber - 1];
                page.Rotate = NormalizeRotation(page.Rotate + degrees);
            }

            SaveAtomically(output, outputPath);
        });
    }

    /// <summary>
    /// Rebuilds a PDF using the supplied one-based page order. Omitted pages
    /// are deleted and repeated page numbers create additional copies. The
    /// list must contain at least one valid page number.
    /// </summary>
    public Task ReorderAndDeleteAsync(
        string inputPath,
        IReadOnlyList<int> newOneBasedPageOrder,
        string outputPath,
        string? password = null)
    {
        var sourcePath = ValidateInputPath(inputPath);
        ValidateOutputPath(outputPath);
        ArgumentNullException.ThrowIfNull(newOneBasedPageOrder);
        var requestedOrder = newOneBasedPageOrder.ToArray();

        return Task.Run(() =>
        {
            using var input = OpenForImport(sourcePath, password);
            var pageNumbers = ValidatePageSelection(requestedOrder, input.Document.Pages.Count, allowEmpty: false, allowDuplicates: true);
            using var output = new PdfDocument();

            foreach (var pageNumber in pageNumbers)
                output.AddPage(input.Document.Pages[pageNumber - 1]);

            SaveAtomically(output, outputPath);
        });
    }

    /// <summary>
    /// Parses and validates comma-separated one-based page ranges.
    /// Every comma-separated segment is returned as a separate group so it
    /// can be used directly by SplitByRangesAsync.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<int>> ParsePageRanges(
        string rangeExpression,
        int pageCount)
    {
        if (string.IsNullOrWhiteSpace(rangeExpression))
            throw new ArgumentException("Enter one or more page ranges.", nameof(rangeExpression));
        if (pageCount < 1)
            throw new ArgumentOutOfRangeException(nameof(pageCount), "The PDF must contain at least one page.");

        var groups = new List<IReadOnlyList<int>>();
        var seenPages = new HashSet<int>();

        foreach (var rawSegment in rangeExpression.Split(',', StringSplitOptions.TrimEntries))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0)
                throw new FormatException("The page range contains an empty segment.");

            var parts = segment.Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length is < 1 or > 2 ||
                !int.TryParse(parts[0], out var firstPage) ||
                (parts.Length == 2 && !int.TryParse(parts[1], out _)))
            {
                throw new FormatException($"'{segment}' is not a valid page number or range.");
            }

            var lastPage = parts.Length == 2 ? int.Parse(parts[1]) : firstPage;
            if (firstPage < 1 || lastPage < 1 || firstPage > pageCount || lastPage > pageCount)
                throw new ArgumentOutOfRangeException(nameof(rangeExpression),
                    $"Range '{segment}' is outside the document page range (1-{pageCount}).");
            if (lastPage < firstPage)
                throw new FormatException($"Range '{segment}' must be in ascending order.");

            var group = new List<int>();
            for (var pageNumber = firstPage; pageNumber <= lastPage; pageNumber++)
            {
                if (!seenPages.Add(pageNumber))
                    throw new FormatException($"Page {pageNumber} appears more than once in the range expression.");

                group.Add(pageNumber);
            }

            groups.Add(group);
        }

        return groups;
    }

    private static ImportedPdf OpenForImport(string path, string? password)
    {
        try
        {
            // ReadAllBytes closes the source file handle immediately. PDFsharp
            // retains only this MemoryStream while the imported document is alive.
            var bytes = File.ReadAllBytes(path);
            var stream = new MemoryStream(bytes, writable: false);
            try
            {
                var document = password is null
                    ? PdfReader.Open(stream, PdfDocumentOpenMode.Import)
                    : PdfReader.Open(stream, password, PdfDocumentOpenMode.Import);

                return new ImportedPdf(document, stream);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        catch (Exception exception) when (IsPasswordFailure(exception))
        {
            throw new PdfPageOrganizerPasswordException(path, exception);
        }
    }

    private static bool IsPasswordFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current.GetType().Name.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void CopyAllPages(PdfDocument source, PdfDocument destination)
    {
        for (var pageIndex = 0; pageIndex < source.Pages.Count; pageIndex++)
            destination.AddPage(source.Pages[pageIndex]);
    }

    private static IReadOnlyList<int> ValidatePageSelection(
        IReadOnlyCollection<int> pageNumbers,
        int pageCount,
        bool allowEmpty,
        bool allowDuplicates = false)
    {
        if (!allowEmpty && pageNumbers.Count == 0)
            throw new ArgumentException("Select at least one page.", nameof(pageNumbers));

        var seen = new HashSet<int>();
        foreach (var pageNumber in pageNumbers)
        {
            if (pageNumber < 1 || pageNumber > pageCount)
                throw new ArgumentOutOfRangeException(nameof(pageNumbers),
                    $"Page {pageNumber} is outside the document page range (1-{pageCount}).");
            if (!seen.Add(pageNumber) && !allowDuplicates)
                throw new ArgumentException($"Page {pageNumber} appears more than once.", nameof(pageNumbers));
        }

        return pageNumbers.ToArray();
    }

    private static string ValidateInputPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A source PDF path is required.", nameof(path));

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The selected PDF file could not be found.", fullPath);

        return fullPath;
    }

    private static void ValidateOutputPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A destination PDF path is required.", nameof(path));
    }

    private static void EnsureHasPages(PdfDocument document, string message)
    {
        if (document.Pages.Count == 0)
            throw new InvalidDataException(message);
    }

    private static void SaveAtomically(PdfDocument document, string outputPath)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var outputDirectory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new IOException("The destination folder could not be determined.");

        Directory.CreateDirectory(outputDirectory);
        var temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileNameWithoutExtension(fullPath)}.{Guid.NewGuid():N}.pps-tmp.pdf");

        try
        {
            document.Save(temporaryPath);
            File.Move(temporaryPath, fullPath, overwrite: true);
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
                // Best-effort temporary-file cleanup. The original remains intact.
            }
        }
    }

    private static string BuildRangeFileName(string sourcePath, IReadOnlyList<int> pages)
    {
        var labels = new List<string>();
        var start = pages[0];
        var previous = start;

        for (var index = 1; index <= pages.Count; index++)
        {
            if (index < pages.Count && pages[index] == previous + 1)
            {
                previous = pages[index];
                continue;
            }

            labels.Add(start == previous ? $"{start:D3}" : $"{start:D3}-{previous:D3}");
            if (index < pages.Count)
            {
                start = pages[index];
                previous = start;
            }
        }

        var suffix = string.Join("_", labels);
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        return $"{baseName}_pages_{suffix}.pdf";
    }

    private static int NormalizeRotation(int rotation)
    {
        rotation %= 360;
        return rotation < 0 ? rotation + 360 : rotation;
    }

    private sealed class ImportedPdf : IDisposable
    {
        public PdfDocument Document { get; }
        private readonly MemoryStream _stream;

        public ImportedPdf(PdfDocument document, MemoryStream stream)
        {
            Document = document;
            _stream = stream;
        }

        public void Dispose()
        {
            Document.Dispose();
            _stream.Dispose();
        }
    }
}
