using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using PdfSharp.Pdf;
using PPS.App.Services;
using PPS.PdfEngine;

namespace PPS.Tests;

public sealed class PdfProfessionalToolsServiceTests
{
    private readonly PdfProfessionalToolsService _service = new();

    [Fact]
    public void ReadMetadata_ReturnsDocumentProperties()
    {
        var source = CreateMetadataPdf(
            "Original title",
            "Original author",
            "Original subject",
            "original, keywords",
            "Original creator");

        try
        {
            var metadata = _service.ReadMetadata(source);

            Assert.Equal("Original title", metadata.Title);
            Assert.Equal("Original author", metadata.Author);
            Assert.Equal("Original subject", metadata.Subject);
            Assert.Equal("original, keywords", metadata.Keywords);
            Assert.Equal("Original creator", metadata.Creator);
            Assert.NotNull(metadata.Producer);
        }
        finally
        {
            DeleteFiles(source);
        }
    }

    [Fact]
    public void SaveMetadataCopy_UpdatesSupportedFieldsAndKeepsSourceUnchanged()
    {
        var source = CreateMetadataPdf(
            "Original title",
            "Original author",
            "Original subject",
            "original, keywords",
            "Original creator");
        var output = TemporaryPath("metadata-copy");

        try
        {
            var sourceBefore = _service.ReadMetadata(source);
            var replacement = new PdfDocumentMetadata(
                "Updated title",
                "Updated author",
                "Updated subject",
                "updated, keywords",
                "Updated creator",
                "Producer values are managed by PDFsharp");

            _service.SaveMetadataCopy(source, output, replacement);

            var updated = _service.ReadMetadata(output);
            var sourceAfter = _service.ReadMetadata(source);

            Assert.Equal("Updated title", updated.Title);
            Assert.Equal("Updated author", updated.Author);
            Assert.Equal("Updated subject", updated.Subject);
            Assert.Equal("updated, keywords", updated.Keywords);
            Assert.Equal("Updated creator", updated.Creator);
            Assert.Equal(sourceBefore.Producer, updated.Producer);
            Assert.Equal(sourceBefore, sourceAfter);
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void SaveMetadataCopy_RejectsSourceAsDestination()
    {
        var source = CreateMetadataPdf("Protected source", "Author", "", "", "");

        try
        {
            var before = _service.ReadMetadata(source);
            var metadata = new PdfDocumentMetadata(
                "Must not replace source", "", "", "", "", "");

            Assert.Throws<InvalidOperationException>(() =>
                _service.SaveMetadataCopy(source, source, metadata));

            Assert.Equal(before, _service.ReadMetadata(source));
        }
        finally
        {
            DeleteFiles(source);
        }
    }

    [Fact]
    public void SaveMetadataCopy_RejectsOversizedMetadataBeforeCreatingOutput()
    {
        var source = CreateMetadataPdf("Source", "", "", "", "");
        var output = TemporaryPath("metadata-too-long");
        var metadata = new PdfDocumentMetadata(
            new string('T', 513), "", "", "", "", "");

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                _service.SaveMetadataCopy(source, output, metadata));

            Assert.False(File.Exists(output));
            Assert.Equal("Source", _service.ReadMetadata(source).Title);
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void CompareText_ReportsChangedAndAdditionalPages()
    {
        var left = CreateTextPdf("Shared first page", "Old second page");
        var right = CreateTextPdf("Shared first page", "Revised second page", "New third page");

        try
        {
            var result = _service.CompareText(left, right);

            Assert.Equal(2, result.LeftPageCount);
            Assert.Equal(3, result.RightPageCount);
            Assert.Equal(new[] { 2, 3 }, result.ChangedPages.Select(page => page.PageNumber));
            Assert.Contains("Old second page", result.ChangedPages[0].LeftText);
            Assert.Contains("Revised second page", result.ChangedPages[0].RightText);
            Assert.Equal(string.Empty, result.ChangedPages[1].LeftText);
            Assert.Contains("New third page", result.ChangedPages[1].RightText);
        }
        finally
        {
            DeleteFiles(left, right);
        }
    }

    [Fact]
    public void CompareText_RejectsComparingFileToItself()
    {
        var source = CreateTextPdf("Same document");

        try
        {
            Assert.Throws<ArgumentException>(() => _service.CompareText(source, source));
        }
        finally
        {
            DeleteFiles(source);
        }
    }

    [Fact]
    public void CompareText_HonoursCancellation()
    {
        var left = CreateTextPdf("First version");
        var right = CreateTextPdf("Second version");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        try
        {
            Assert.Throws<OperationCanceledException>(() =>
                _service.CompareText(left, right, cancellation.Token));
        }
        finally
        {
            DeleteFiles(left, right);
        }
    }

    [Fact]
    public void AddBatesNumbering_StampsCopyAndPreservesSourceText()
    {
        var source = CreateTextPdf("Confidential contract");
        var output = TemporaryPath("bates-copy");

        try
        {
            var stampedPages = _service.AddBatesNumbering(
                source,
                output,
                "CASE-",
                startingNumber: 12,
                digits: 6,
                matterLabel: "Matter Alpha",
                footerText: "Exhibit A");

            Assert.Equal(1, stampedPages);
            Assert.True(File.Exists(output));

            using var stampedSession = new PdfDocumentSession(output);
            var stampedText = stampedSession.GetPageText(1);
            Assert.Contains("Confidential contract", stampedText);
            Assert.Contains("CASE-000012", stampedText);
            Assert.Contains("Matter Alpha", stampedText);
            Assert.Contains("Exhibit A", stampedText);
            Assert.Contains("Page 1 of 1", stampedText);

            using var originalSession = new PdfDocumentSession(source);
            var originalText = originalSession.GetPageText(1);
            Assert.Contains("Confidential contract", originalText);
            Assert.DoesNotContain("CASE-000012", originalText);
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void AddBatesNumbering_RejectsUnsupportedDigitCountWithoutCreatingOutput()
    {
        var source = CreateTextPdf("Source document");
        var output = TemporaryPath("bates-invalid");

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                _service.AddBatesNumbering(
                    source, output, "CASE-", startingNumber: 1, digits: 13));

            Assert.False(File.Exists(output));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void CompressPdf_RejectsInvalidDpiBeforeCreatingOutput()
    {
        var source = CreateTextPdf("Source document");
        var output = TemporaryPath("compression-invalid");

        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                _service.CompressPdf(source, output, dpi: 72, jpegQuality: 82));

            Assert.False(File.Exists(output));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void RedactSelectableText_RejectsEmptyTermsBeforeCreatingOutput()
    {
        var source = CreateTextPdf("Sensitive source text");
        var output = TemporaryPath("redaction-empty");

        try
        {
            Assert.Throws<ArgumentException>(() =>
                _service.RedactSelectableText(source, output, Array.Empty<string>(), dpi: 200));

            Assert.False(File.Exists(output));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void CompressPdf_CreatesImageOnlyCopyAndLeavesSourceTextIntact()
    {
        var source = CreateTextPdf("Original selectable contract text");
        var output = TemporaryPath("compression-copy");

        try
        {
            var pageCount = _service.CompressPdf(source, output, dpi: 96, jpegQuality: 70);

            Assert.Equal(1, pageCount);
            Assert.True(File.Exists(output));

            using var compressedSession = new PdfDocumentSession(output);
            Assert.Equal(1, compressedSession.PageCount);
            Assert.True(string.IsNullOrWhiteSpace(compressedSession.GetPageText(1)));
            Assert.NotEmpty(compressedSession.RenderPage(1).BgraPixels);

            using var originalSession = new PdfDocumentSession(source);
            Assert.Contains("Original selectable contract text", originalSession.GetPageText(1));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void RedactSelectableText_BurnsMaskIntoOutputAndKeepsOriginalUnchanged()
    {
        const string secret = "TARGETSECRET";
        var source = CreateTextPdf("Confidential matter " + secret);
        var output = TemporaryPath("redaction-copy");

        try
        {
            using var searchSession = new PdfDocumentSession(source);
            var region = Assert.Single(Assert.Single(searchSession.SearchText(secret)).Regions);

            var matchCount = _service.RedactSelectableText(
                source, output, new[] { secret }, dpi: 144);

            Assert.Equal(1, matchCount);
            Assert.True(File.Exists(output));

            using var sanitizedSession = new PdfDocumentSession(output);
            Assert.Equal(1, sanitizedSession.PageCount);
            Assert.DoesNotContain(secret, sanitizedSession.GetPageText(1));

            var rendered = sanitizedSession.RenderPage(1);
            var sampleX = Math.Clamp(
                (int)Math.Round((region.X + region.Width / 2.0) * 96.0 / 72.0),
                0,
                rendered.PixelWidth - 1);
            var sampleY = Math.Clamp(
                (int)Math.Round((region.Y + region.Height / 2.0) * 96.0 / 72.0),
                0,
                rendered.PixelHeight - 1);
            var pixelOffset = checked(sampleY * rendered.Stride + sampleX * 4);

            Assert.InRange((int)rendered.BgraPixels[pixelOffset], 0, 16);
            Assert.InRange((int)rendered.BgraPixels[pixelOffset + 1], 0, 16);
            Assert.InRange((int)rendered.BgraPixels[pixelOffset + 2], 0, 16);

            using var originalSession = new PdfDocumentSession(source);
            Assert.Contains(secret, originalSession.GetPageText(1));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    private static string CreateMetadataPdf(
        string title,
        string author,
        string subject,
        string keywords,
        string creator)
    {
        var path = TemporaryPath("metadata-source");
        using var document = new PdfDocument();
        document.Info.Title = title;
        document.Info.Author = author;
        document.Info.Subject = subject;
        document.Info.Keywords = keywords;
        document.Info.Creator = creator;
        document.AddPage();
        document.Save(path);
        return path;
    }

    private static string CreateTextPdf(params string[] pageTexts)
    {
        if (pageTexts.Length == 0)
            throw new ArgumentException("At least one page is required.", nameof(pageTexts));

        var fontObjectNumber = 3 + (pageTexts.Length * 2);
        var pageObjectNumbers = pageTexts
            .Select((_, index) => 3 + (index * 2))
            .ToArray();
        var kids = string.Join(" ", pageObjectNumbers.Select(number => $"{number} 0 R"));

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{kids}] /Count {pageTexts.Length} >>"
        };

        foreach (var pageText in pageTexts)
        {
            var pageObjectNumber = objects.Count + 1;
            var contentObjectNumber = pageObjectNumber + 1;
            var content = $"BT /F1 18 Tf 40 320 Td ({EscapePdfLiteral(pageText)}) Tj ET\n";

            objects.Add(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] " +
                $"/Resources << /Font << /F1 {fontObjectNumber} 0 R >> >> " +
                $"/Contents {contentObjectNumber} 0 R >>");
            objects.Add(
                $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream");
        }

        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();

        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(builder.ToString()));
            builder.Append($"{index + 1} 0 obj\n");
            builder.Append(objects[index]);
            builder.Append("\nendobj\n");
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(builder.ToString());
        builder.Append($"xref\n0 {objects.Count + 1}\n");
        builder.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
            builder.Append($"{offset:0000000000} 00000 n \n");

        builder.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\n");
        builder.Append($"startxref\n{xrefOffset}\n%%EOF\n");

        var path = TemporaryPath("text-source");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(builder.ToString()));
        return path;
    }

    private static string EscapePdfLiteral(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private static string TemporaryPath(string prefix) =>
        Path.Combine(Path.GetTempPath(), $"pps-professional-{prefix}-{Guid.NewGuid():N}.pdf");

    private static void DeleteFiles(params string[] paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
