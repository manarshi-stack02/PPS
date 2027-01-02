using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PdfSharp.Pdf.IO;
using PPS.PdfEngine;

namespace PPS.Tests;

public sealed class PdfSignatureServiceTests
{
    [Fact]
    public void CreatesVisibleCmsSignatureWithoutRemovingExistingPageAnnotations()
    {
        var sourcePath = CreateTemporaryPdf();
        var outputPath = Path.Combine(Path.GetTempPath(), $"pps-signed-{Guid.NewGuid():N}.pdf");

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=PPS Test Signer",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, critical: true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(14));

        try
        {
            PdfSignatureService.Sign(
                sourcePath,
                outputPath,
                certificate,
                pageNumber: 1,
                x: 12,
                top: 18,
                width: 180,
                height: 56);

            Assert.True(File.Exists(outputPath));

            var signatures = PdfSignatureService.ReadSignatures(outputPath);
            var signature = Assert.Single(signatures);
            Assert.True(signature.IsCryptographicallyValid);
            Assert.Contains("Signature intact", signature.Status);

            var outputText = Encoding.Latin1.GetString(File.ReadAllBytes(outputPath));
            Assert.Contains("/Subtype /Widget", outputText);
            Assert.Contains("/Type /Sig", outputText);
            Assert.Contains("/AP << /N", outputText);
            Assert.Contains("/Subtype /Link", outputText);

            using (var signedPdf = PdfReader.Open(outputPath, PdfDocumentOpenMode.Import))
            {
                Assert.Equal(1, signedPdf.Pages.Count);
                Assert.True(signedPdf.Pages[0].HasAnnotations);
                Assert.True(signedPdf.Pages[0].Annotations.Count >= 2);
            }

            // The signature widget's normal appearance stream must be visible in
            // the same PDFium bitmap used by the PPS reader, not only in metadata.
            using var signedSession = new PdfDocumentSession(outputPath);
            var rendered = signedSession.RenderPage(1);
            var stampPixel = (int)(25 * (96.0 / 72.0)) * rendered.Stride +
                             (int)(30 * (96.0 / 72.0)) * 4;
            var stampRed = rendered.BgraPixels[stampPixel + 2];
            var stampGreen = rendered.BgraPixels[stampPixel + 1];
            Assert.True(
                stampRed < 250 || stampGreen < 250,
                "PDFium should render the signature appearance stream onto the document page.");
        }
        finally
        {
            if (File.Exists(sourcePath)) File.Delete(sourcePath);
            if (File.Exists(outputPath)) File.Delete(outputPath);
        }
    }

    private static string CreateTemporaryPdf()
    {
        const string pageContent = "BT /F1 18 Tf 40 320 Td (PPS digital signature test) Tj ET\n";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R /Annots [6 0 R] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(pageContent)} >>\nstream\n{pageContent}endstream",
            "<< /Type /Annot /Subtype /Link /Rect [10 10 90 30] /Border [0 0 0] /A << /S /URI /URI (https://example.org) >> >>"
        };

        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(builder.ToString()));
            builder.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(builder.ToString());
        builder.Append($"xref\n0 {objects.Length + 1}\n");
        builder.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
            builder.Append($"{offset:0000000000} 00000 n \n");
        builder.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\n");
        builder.Append($"startxref\n{xrefOffset}\n%%EOF\n");

        var path = Path.Combine(Path.GetTempPath(), $"pps-sign-source-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(builder.ToString()));
        return path;
    }
}
