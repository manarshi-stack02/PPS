using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PPS.App.Services;

public sealed record PdfDocumentMetadata(
    string Title, string Author, string Subject, string Keywords, string Creator, string Producer);

public sealed record PdfProfessionalToolProgress(
    int CompletedPages, int TotalPages, int CurrentPage, string Stage);

public sealed record PdfPageTextComparison(int PageNumber, string LeftText, string RightText)
{
    public string PageLabel => "Page " + PageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + " · Different";
}

public sealed record PdfTextComparisonResult(
    int LeftPageCount, int RightPageCount, System.Collections.Generic.IReadOnlyList<PdfPageTextComparison> ChangedPages);

/// <summary>Shared local-only PDF operations for the Professional Tools workspace.</summary>
public sealed partial class PdfProfessionalToolsService
{
    public PdfDocumentMetadata ReadMetadata(string pdfPath)
    {
        var fullPath = ValidateInput(pdfPath);
        using var stream = new MemoryStream(File.ReadAllBytes(fullPath), writable: false);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        var info = document.Info;
        return new PdfDocumentMetadata(
            info.Title ?? string.Empty,
            info.Author ?? string.Empty,
            info.Subject ?? string.Empty,
            info.Keywords ?? string.Empty,
            info.Creator ?? string.Empty,
            info.Producer ?? string.Empty);
    }

    public void SaveMetadataCopy(string sourcePath, string outputPath, PdfDocumentMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        var source = ValidateInput(sourcePath);
        var destination = ValidateOutput(source, outputPath);
        ValidateMetadata(metadata);

        using var stream = new MemoryStream(File.ReadAllBytes(source), writable: false);
        using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Modify);
        ApplyMetadata(document.Info, metadata);
        SaveAtomically(document, destination);
    }

    private static void ApplyMetadata(PdfDocumentInformation info, PdfDocumentMetadata metadata)
    {
        info.Title = metadata.Title ?? string.Empty;
        info.Author = metadata.Author ?? string.Empty;
        info.Subject = metadata.Subject ?? string.Empty;
        info.Keywords = metadata.Keywords ?? string.Empty;
        info.Creator = metadata.Creator ?? string.Empty;
        // PDFsharp exposes Producer as read-only; preserve the source value.
    }

    private static void ValidateMetadata(PdfDocumentMetadata metadata)
    {
        if ((metadata.Title?.Length ?? 0) > 512 ||
            (metadata.Author?.Length ?? 0) > 512 ||
            (metadata.Subject?.Length ?? 0) > 1024 ||
            (metadata.Keywords?.Length ?? 0) > 2000 ||
            (metadata.Creator?.Length ?? 0) > 512 ||
            (metadata.Producer?.Length ?? 0) > 512)
            throw new ArgumentOutOfRangeException(nameof(metadata), "One or more metadata fields exceed their supported length.");
    }

    private static string ValidateInput(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Select a source PDF.", nameof(path));
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The selected PDF could not be found.", fullPath);
        return fullPath;
    }

    private static string ValidateOutput(string sourcePath, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Choose a destination PDF path.", nameof(outputPath));
        var fullPath = Path.GetFullPath(outputPath);
        if (string.Equals(sourcePath, fullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a new output filename. PPS never overwrites the source PDF with these tools.");
        return fullPath;
    }

    private static void SaveAtomically(PdfDocument document, string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new IOException("The destination folder could not be determined.");
        Directory.CreateDirectory(directory);

        var temporaryPath = Path.Combine(
            directory,
            "." + Path.GetFileNameWithoutExtension(outputPath) + "." +
            Guid.NewGuid().ToString("N") + ".pps-tmp.pdf");
        try
        {
            document.Save(temporaryPath);
            File.Move(temporaryPath, outputPath, overwrite: true);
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
                // Best-effort cleanup; the source PDF is never changed.
            }
        }
    }
}
