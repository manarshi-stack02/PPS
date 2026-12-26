using System;
using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PPS.PdfEngine;

namespace PPS.Tests;

public sealed class PdfSearchablePdfWriterTests
{
    [Fact]
    public void SaveCopy_AddsInvisibleSelectableTextAndKeepsSourceFileAvailable()
    {
        var sourcePath = TemporaryPath("scanned-source");
        var outputPath = TemporaryPath("searchable-output");

        try
        {
            using (var source = new PdfDocument())
            {
                var page = source.AddPage();
                page.Width = XUnit.FromPoint(300);
                page.Height = XUnit.FromPoint(400);
                source.Save(sourcePath);
            }

            using (var session = new PdfDocumentSession(sourcePath))
            {
                session.SaveSearchableCopy(outputPath,
                [
                    new PdfSearchablePageText(
                        1,
                        [
                            new PdfSearchableWord("PPS", 0.10, 0.15, 0.16, 0.035),
                            new PdfSearchableWord("SEARCHABLE", 0.28, 0.15, 0.42, 0.035),
                            new PdfSearchableWord("PDF", 0.73, 0.15, 0.14, 0.035)
                        ])
                ]);
            }

            using (var result = PdfReader.Open(outputPath, PdfDocumentOpenMode.Import))
                Assert.Single(result.Pages);

            using (var searchable = new PdfDocumentSession(outputPath))
            {
                var text = searchable.GetPageText(1).ToUpperInvariant();
                Assert.Contains("PPS", text);
                Assert.Contains("SEARCHABLE", text);
                Assert.Contains("PDF", text);
            }

            var movedSource = sourcePath + ".moved";
            File.Move(sourcePath, movedSource);
            File.Move(movedSource, sourcePath);
        }
        finally
        {
            if (File.Exists(sourcePath))
                File.Delete(sourcePath);
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    [Fact]
    public void SaveCopy_AppliesAClockwisePageRotationDelta()
    {
        var sourcePath = TemporaryPath("rotation-source");
        var outputPath = TemporaryPath("rotation-output");

        try
        {
            using (var source = new PdfDocument())
            {
                source.AddPage();
                source.Save(sourcePath);
            }

            using (var session = new PdfDocumentSession(sourcePath))
            {
                session.SetPageRotation(1, 90);
                session.SaveSearchableCopy(outputPath,
                [
                    new PdfSearchablePageText(
                        1,
                        [new PdfSearchableWord("ROTATED", 0.1, 0.1, 0.5, 0.06)],
                        RotationDegrees: 90)
                ]);
            }

            using var result = PdfReader.Open(outputPath, PdfDocumentOpenMode.Import);
            Assert.Equal(90, result.Pages[0].Rotate);
        }
        finally
        {
            if (File.Exists(sourcePath))
                File.Delete(sourcePath);
            if (File.Exists(outputPath))
                File.Delete(outputPath);
        }
    }

    private static string TemporaryPath(string prefix) =>
        Path.Combine(Path.GetTempPath(), $"pps-{prefix}-{Guid.NewGuid():N}.pdf");
}
