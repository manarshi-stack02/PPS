using System;
using System.Collections.Generic;
using System.IO;
using PdfSharp.Pdf.IO;
using PPS.PdfEngine;

namespace PPS.Tests;

public sealed class PdfPageOrganizerServiceTests
{
    private readonly PdfPageOrganizerService _service = new();

    [Fact]
    public async Task MergeAsync_AppendsPagesInInputOrderAndReleasesInputs()
    {
        var first = CreatePdf(100, 110);
        var second = CreatePdf(200, 210);
        var third = CreatePdf(300, 310);
        var output = TemporaryPath("merge");

        try
        {
            await _service.MergeAsync(new[] { first, second, third }, output);

            using var merged = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(6, merged.Pages.Count);
            Assert.Equal(new[] { 100d, 110d, 200d, 210d, 300d, 310d },
                ReadPageWidths(merged));

            // All source paths can be renamed after the operation has completed.
            foreach (var sourcePath in new[] { first, second, third })
            {
                var movedPath = sourcePath + ".moved";
                File.Move(sourcePath, movedPath);
                File.Move(movedPath, sourcePath);
            }
        }
        finally
        {
            DeleteFiles(first, second, third, output);
        }
    }

    [Fact]
    public async Task ExtractPagesAsync_PreservesRequestedPageOrder()
    {
        var source = CreatePdf(100, 200, 300, 400);
        var output = TemporaryPath("extract");

        try
        {
            await _service.ExtractPagesAsync(source, new[] { 4, 2 }, output);

            using var extracted = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(2, extracted.Pages.Count);
            Assert.Equal(new[] { 400d, 200d }, ReadPageWidths(extracted));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public void ParsePageRanges_ParsesSeparateAndContinuousGroups()
    {
        var ranges = PdfPageOrganizerService.ParsePageRanges("1-3, 5, 7-9", 10);

        Assert.Equal(3, ranges.Count);
        Assert.Equal(new[] { 1, 2, 3 }, ranges[0]);
        Assert.Equal(new[] { 5 }, ranges[1]);
        Assert.Equal(new[] { 7, 8, 9 }, ranges[2]);
    }

    [Fact]
    public void ParsePageRanges_RejectsDuplicatesAndOutOfRangePages()
    {
        Assert.Throws<FormatException>(() =>
            PdfPageOrganizerService.ParsePageRanges("1-3, 3-5", 8));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PdfPageOrganizerService.ParsePageRanges("1-9", 8));
        Assert.Throws<FormatException>(() =>
            PdfPageOrganizerService.ParsePageRanges("4-2", 8));
    }

    [Fact]
    public async Task SplitByRangesAsync_CreatesOnePdfPerRangeGroup()
    {
        var source = CreatePdf(100, 110, 120, 130, 140, 150);
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"pps-split-{Guid.NewGuid():N}");

        try
        {
            await _service.SplitByRangesAsync(source, "1-2, 4, 6", outputDirectory);

            var files = Directory.GetFiles(outputDirectory, "*.pdf");
            Assert.Equal(3, files.Length);

            var pageCounts = new List<int>();
            foreach (var file in files)
            {
                using var split = PdfReader.Open(file, PdfDocumentOpenMode.Import);
                pageCounts.Add(split.Pages.Count);
            }

            Assert.Equal(new[] { 2, 1, 1 }, pageCounts.OrderByDescending(x => x));
        }
        finally
        {
            DeleteFiles(source);
            if (Directory.Exists(outputDirectory))
                Directory.Delete(outputDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task RotatePagesAsync_AddsQuarterTurnRotations()
    {
        var source = CreatePdf(100, 110, 120);
        var output = TemporaryPath("rotate");

        try
        {
            await _service.RotatePagesAsync(source,
                new Dictionary<int, int> { [1] = 90, [2] = 180, [3] = 270 },
                output);

            using var rotated = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(new[] { 90, 180, 270 },
                new[] { rotated.Pages[0].Rotate, rotated.Pages[1].Rotate, rotated.Pages[2].Rotate });
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public async Task ReorderAndDeleteAsync_ReordersPagesAndOmitsUnselectedPages()
    {
        var source = CreatePdf(100, 200, 300, 400, 500);
        var output = TemporaryPath("reorder");

        try
        {
            await _service.ReorderAndDeleteAsync(source, new[] { 5, 2, 4 }, output);

            using var reordered = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(3, reordered.Pages.Count);
            Assert.Equal(new[] { 500d, 200d, 400d }, ReadPageWidths(reordered));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public async Task ReorderAndDeleteAsync_RejectsEmptyPageOrders()
    {
        var source = CreatePdf(100, 200);
        var output = TemporaryPath("empty-order");

        try
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                _service.ReorderAndDeleteAsync(source, Array.Empty<int>(), output));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    [Fact]
    public async Task ReorderAndDeleteAsync_DuplicatesPagesWhenPageOrderRepeats()
    {
        var source = CreatePdf(100, 200, 300);
        var output = TemporaryPath("duplicate-pages");

        try
        {
            await _service.ReorderAndDeleteAsync(source, new[] { 3, 1, 3, 2 }, output);

            using var duplicated = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(4, duplicated.Pages.Count);
            Assert.Equal(new[] { 300d, 100d, 300d, 200d }, ReadPageWidths(duplicated));
        }
        finally
        {
            DeleteFiles(source, output);
        }
    }

    private static string CreatePdf(params int[] pageWidths)
    {
        var path = TemporaryPath("source");
        using var document = new PdfSharp.Pdf.PdfDocument();

        foreach (var width in pageWidths)
        {
            var page = document.AddPage();
            page.Width = PdfSharp.Drawing.XUnit.FromPoint(width);
            page.Height = PdfSharp.Drawing.XUnit.FromPoint(300);
        }

        document.Save(path);
        return path;
    }

    private static double[] ReadPageWidths(PdfSharp.Pdf.PdfDocument document)
    {
        var widths = new double[document.Pages.Count];
        for (var index = 0; index < document.Pages.Count; index++)
            widths[index] = Math.Round(document.Pages[index].Width.Point);
        return widths;
    }

    private static string TemporaryPath(string prefix) =>
        Path.Combine(Path.GetTempPath(), $"pps-{prefix}-{Guid.NewGuid():N}.pdf");

    private static void DeleteFiles(params string[] paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
