using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Pdf.IO;

namespace PPS.PdfEngine;

public sealed record PdfSignatureInfo(
    string SignerName,
    string SigningDate,
    string Status,
    bool? IsCryptographicallyValid);

/// <summary>
/// Adds a detached CMS signature as a PDF incremental update. The previous
/// revision remains byte-for-byte intact, allowing earlier signatures to
/// retain their original ByteRange validation.
/// </summary>
public static class PdfSignatureService
{
    private const int ReservedSignatureBytes = 32768;
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

    public static void Sign(
        string inputPath,
        string outputPath,
        X509Certificate2 certificate,
        int pageNumber,
        double x,
        double top,
        double width,
        double height,
        string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
            throw new FileNotFoundException("Select an existing PDF before signing.", inputPath);
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("A destination PDF path is required.", nameof(outputPath));
        if (!certificate.HasPrivateKey)
            throw new InvalidOperationException("The selected certificate does not have an accessible private key.");

        var now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime())
            throw new InvalidOperationException("The selected certificate is outside its validity period.");

        var sourceFullPath = Path.GetFullPath(inputPath);
        var destinationFullPath = Path.GetFullPath(outputPath);
        if (string.Equals(sourceFullPath, destinationFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Save the signed PDF to a new file. The original document must remain untouched.");

        int pageObjectNumber;
        int pageGeneration;
        double pageHeight;
        using (var pdf = PdfReader.Open(sourceFullPath, PdfDocumentOpenMode.Import))
        {
            if (pageNumber < 1 || pageNumber > pdf.Pages.Count)
                throw new ArgumentOutOfRangeException(nameof(pageNumber), "The signature page is outside the document.");
            var page = pdf.Pages[pageNumber - 1];
            var pageReference = page.Reference
                ?? throw new InvalidDataException("PDFsharp could not resolve the selected page reference.");
            pageObjectNumber = pageReference.ObjectID.ObjectNumber;
            pageGeneration = pageReference.ObjectID.GenerationNumber;
            pageHeight = page.Height.Point;
        }

        if (!double.IsFinite(x) || !double.IsFinite(top) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            x < 0 || top < 0 || width < 72 || height < 30 ||
            x + width > 20000 || top + height > pageHeight)
            throw new ArgumentOutOfRangeException(nameof(width), "The visible signature rectangle must be positive and fit inside the selected page.");

        var sourceBytes = File.ReadAllBytes(sourceFullPath);
        var source = Encoding.Latin1.GetString(sourceBytes);
        var trailer = PdfSyntax.ReadLastTrailer(source);
        if (PdfSyntax.GetEntryValue(trailer, "/Encrypt") is not null)
            throw new NotSupportedException("Signing encrypted PDFs is not supported in this basic signing workflow. Save an unencrypted copy first.");

        var previousXref = PdfSyntax.ReadLastStartXref(source);
        var oldSize = PdfSyntax.ReadIntegerEntry(trailer, "/Size");
        var rootReference = PdfSyntax.GetEntryValue(trailer, "/Root")
            ?? throw new InvalidDataException("The PDF trailer does not contain a catalog reference.");
        var rootId = PdfSyntax.ParseReference(rootReference);
        var rootDictionary = PdfSyntax.ReadIndirectDictionary(source, rootId.Number, rootId.Generation);

        var pageDictionary = PdfSyntax.ReadIndirectDictionary(
            source,
            pageObjectNumber,
            pageGeneration);
        var existingAnnots = PdfSyntax.ReadArrayContents(
            source,
            PdfSyntax.GetEntryValue(pageDictionary, "/Annots"));
        var existingAcroFormValue = PdfSyntax.GetEntryValue(rootDictionary, "/AcroForm");
        var acroFormDictionary = existingAcroFormValue is null
            ? "<< >>"
            : PdfSyntax.ResolveDictionary(source, existingAcroFormValue);
        var existingFields = PdfSyntax.ReadArrayContents(
            source,
            PdfSyntax.GetEntryValue(acroFormDictionary, "/Fields"));

        var signatureObjectNumber = oldSize;
        var appearanceObjectNumber = oldSize + 1;
        var widgetObjectNumber = oldSize + 2;
        var annotationsArrayObjectNumber = oldSize + 3;
        var fieldsArrayObjectNumber = oldSize + 4;
        var acroFormObjectNumber = oldSize + 5;
        var pageReferenceText = $"{pageObjectNumber} {pageGeneration} R";

        var signerName = certificate.GetNameInfo(X509NameType.SimpleName, false);
        if (string.IsNullOrWhiteSpace(signerName))
            signerName = certificate.Subject;
        var safeSignerName = PdfSyntax.ToPdfLiteral(signerName);
        var signingDate = now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "Z";
        var fieldName = "PpsSignature_" + Guid.NewGuid().ToString("N");
        var bottom = pageHeight - top - height;

        var appearanceContent = BuildAppearanceContent(
            signerName,
            now,
            width,
            height);
        var appearanceStream = BuildAppearanceStream(appearanceContent, width, height);

        var signatureDictionary =
            "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached " +
            $"/Name ({safeSignerName}) /M (D:{signingDate}) " +
            $"/Reason ({PdfSyntax.ToPdfLiteral(reason ?? "Signed using PPS - Personal PDF Studio")}) " +
            "/ByteRange [0 0000000000 0000000000 0000000000] " +
            $"/Contents <{new string('0', ReservedSignatureBytes * 2)}> >>";

        var widgetDictionary =
            "<< /Type /Annot /Subtype /Widget /FT /Sig /F 4 " +
            $"/T ({fieldName}) /TU (Digitally signed by {safeSignerName}) " +
            $"/Rect [{PdfSyntax.Format(x)} {PdfSyntax.Format(bottom)} {PdfSyntax.Format(x + width)} {PdfSyntax.Format(bottom + height)}] " +
            $"/P {pageReferenceText} /V {signatureObjectNumber} 0 R " +
            $"/AP << /N {appearanceObjectNumber} 0 R >> >>";

        var annotationsArray = "[" + existingAnnots + $" {widgetObjectNumber} 0 R ]";
        var fieldsArray = "[" + existingFields + $" {widgetObjectNumber} 0 R ]";
        var updatedPageDictionary = PdfSyntax.UpsertDictionaryEntry(
            pageDictionary,
            "/Annots",
            $"{annotationsArrayObjectNumber} 0 R");
        var updatedAcroForm = PdfSyntax.UpsertDictionaryEntry(
            acroFormDictionary,
            "/Fields",
            $"{fieldsArrayObjectNumber} 0 R");
        updatedAcroForm = PdfSyntax.UpsertDictionaryEntry(updatedAcroForm, "/SigFlags", "3");
        updatedAcroForm = PdfSyntax.UpsertDictionaryEntry(updatedAcroForm, "/NeedAppearances", "true");
        var updatedRootDictionary = PdfSyntax.UpsertDictionaryEntry(
            rootDictionary,
            "/AcroForm",
            $"{acroFormObjectNumber} 0 R");

        using var output = new MemoryStream();
        output.Write(sourceBytes);
        if (sourceBytes.Length == 0 || sourceBytes[^1] != (byte)'\n')
            PdfSyntax.WriteAscii(output, "\n");

        var offsets = new Dictionary<int, (long Offset, int Generation)>();
        void WriteObject(int number, int generation, string body)
        {
            offsets[number] = (output.Position, generation);
            PdfSyntax.WriteAscii(output, $"{number} {generation} obj\n{body}\nendobj\n");
        }

        WriteObject(signatureObjectNumber, 0, signatureDictionary);
        WriteObject(appearanceObjectNumber, 0, appearanceStream);
        WriteObject(widgetObjectNumber, 0, widgetDictionary);
        WriteObject(annotationsArrayObjectNumber, 0, annotationsArray);
        WriteObject(fieldsArrayObjectNumber, 0, fieldsArray);
        WriteObject(acroFormObjectNumber, 0, updatedAcroForm);
        WriteObject(pageObjectNumber, pageGeneration, updatedPageDictionary);
        WriteObject(rootId.Number, rootId.Generation, updatedRootDictionary);

        var xrefOffset = output.Position;
        PdfSyntax.WriteAscii(output, "xref\n");
        foreach (var entry in offsets.OrderBy(pair => pair.Key))
        {
            PdfSyntax.WriteAscii(output, $"{entry.Key} 1\n");
            PdfSyntax.WriteAscii(
                output,
                $"{entry.Value.Offset:0000000000} {entry.Value.Generation:00000} n \n");
        }

        var newSize = Math.Max(oldSize, offsets.Keys.Max() + 1);
        var info = PdfSyntax.GetEntryValue(trailer, "/Info");
        var id = PdfSyntax.GetEntryValue(trailer, "/ID");
        var trailerText =
            $"<< /Size {newSize} /Root {rootReference} /Prev {previousXref} " +
            (info is null ? string.Empty : $"/Info {info} ") +
            (id is null ? string.Empty : $"/ID {id} ") +
            ">>";
        PdfSyntax.WriteAscii(output, $"trailer\n{trailerText}\nstartxref\n{xrefOffset}\n%%EOF\n");

        var bytes = output.ToArray();
        var signatureObjectBodyStart = PdfSyntax.FindAscii(
            bytes,
            Encoding.ASCII.GetBytes($"{signatureObjectNumber} 0 obj\n"));
        if (signatureObjectBodyStart < 0)
            throw new InvalidDataException("The signature object could not be located in the incremental update.");

        var rangeMarker = Encoding.ASCII.GetBytes("/ByteRange [0 0000000000 0000000000 0000000000]");
        var rangeRelative = PdfSyntax.FindAscii(bytes, rangeMarker, signatureObjectBodyStart);
        var contentsMarker = Encoding.ASCII.GetBytes("/Contents <");
        var contentsRelative = PdfSyntax.FindAscii(bytes, contentsMarker, signatureObjectBodyStart);
        if (rangeRelative < 0 || contentsRelative < 0)
            throw new InvalidDataException("The signature placeholders could not be located.");

        var contentsStart = contentsRelative + contentsMarker.Length - 1;
        var contentsEnd = contentsStart + (ReservedSignatureBytes * 2) + 2;
        var byteRangeText = string.Format(
            CultureInfo.InvariantCulture,
            "/ByteRange [0 {0:0000000000} {1:0000000000} {2:0000000000}]",
            contentsStart,
            contentsEnd,
            bytes.Length - contentsEnd);
        var byteRangeBytes = Encoding.ASCII.GetBytes(byteRangeText);
        if (byteRangeBytes.Length != rangeMarker.Length)
            throw new InvalidDataException("The signature ByteRange placeholder length changed unexpectedly.");
        Buffer.BlockCopy(byteRangeBytes, 0, bytes, rangeRelative, byteRangeBytes.Length);

        var signedData = new byte[checked(contentsStart + bytes.Length - contentsEnd)];
        Buffer.BlockCopy(bytes, 0, signedData, 0, contentsStart);
        Buffer.BlockCopy(
            bytes,
            contentsEnd,
            signedData,
            contentsStart,
            bytes.Length - contentsEnd);

        var cms = new SignedCms(new ContentInfo(signedData), detached: true);
        var cmsSigner = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate)
        {
            DigestAlgorithm = new Oid(Sha256Oid),
            IncludeOption = X509IncludeOption.WholeChain
        };
        cmsSigner.SignedAttributes.Add(new Pkcs9SigningTime(now));
        cms.ComputeSignature(cmsSigner);
        var cmsBytes = cms.Encode();

        if (cmsBytes.Length > ReservedSignatureBytes)
            throw new InvalidOperationException(
                $"The certificate chain requires {cmsBytes.Length:N0} signature bytes, exceeding the reserved {ReservedSignatureBytes:N0} bytes.");

        var signatureHex = Convert.ToHexString(cmsBytes).PadRight(ReservedSignatureBytes * 2, '0');
        var signatureHexBytes = Encoding.ASCII.GetBytes(signatureHex);
        Buffer.BlockCopy(signatureHexBytes, 0, bytes, contentsStart + 1, signatureHexBytes.Length);

        var outputDirectory = Path.GetDirectoryName(destinationFullPath)
            ?? throw new IOException("The destination folder could not be determined.");
        Directory.CreateDirectory(outputDirectory);
        var temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileNameWithoutExtension(destinationFullPath)}.{Guid.NewGuid():N}.pps-signing.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            File.Move(temporaryPath, destinationFullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    public static IReadOnlyList<PdfSignatureInfo> ReadSignatures(string pdfPath)
    {
        if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
            return Array.Empty<PdfSignatureInfo>();

        var bytes = File.ReadAllBytes(pdfPath);
        var source = Encoding.Latin1.GetString(bytes);
        var matches = Regex.Matches(
            source,
            @"/ByteRange\s*\[\s*0\s+(\d+)\s+(\d+)\s+(\d+)\s*\]",
            RegexOptions.CultureInvariant);

        var results = new List<PdfSignatureInfo>();
        foreach (Match match in matches)
        {
            try
            {
                var objectStart = source.LastIndexOf(" obj", match.Index, StringComparison.Ordinal);
                var objectEnd = source.IndexOf("endobj", match.Index, StringComparison.Ordinal);
                if (objectStart < 0 || objectEnd < 0)
                    throw new InvalidDataException("Signature object boundaries are incomplete.");

                var objectText = source.Substring(objectStart, objectEnd - objectStart);
                var contentsMatch = Regex.Match(
                    objectText,
                    @"/Contents\s*<([0-9A-Fa-f\s]+)>",
                    RegexOptions.CultureInvariant);
                if (!contentsMatch.Success)
                    throw new InvalidDataException("Signature contents are missing.");

                var firstLength = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var secondOffset = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                var secondLength = long.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
                var contentsStart = objectStart + contentsMatch.Index + contentsMatch.Value.IndexOf('<');
                var contentsEnd = objectStart + contentsMatch.Index + contentsMatch.Value.LastIndexOf('>') + 1;

                if (firstLength < 0 || secondOffset < contentsEnd ||
                    firstLength > bytes.LongLength || secondLength < 0 ||
                    secondOffset + secondLength > bytes.LongLength ||
                    firstLength != contentsStart)
                    throw new InvalidDataException("The signature ByteRange is invalid.");

                var hex = Regex.Replace(contentsMatch.Groups[1].Value, @"\s+", string.Empty);
                var paddedCms = Convert.FromHexString(hex);
                var cmsLength = PdfSyntax.ReadDerSequenceLength(paddedCms);
                if (cmsLength < 1 || cmsLength > paddedCms.Length)
                    throw new InvalidDataException("The CMS signature block is incomplete.");

                var cmsBytes = paddedCms.AsSpan(0, cmsLength).ToArray();
                var signedContent = new byte[checked((int)(firstLength + secondLength))];
                Buffer.BlockCopy(bytes, 0, signedContent, 0, checked((int)firstLength));
                Buffer.BlockCopy(
                    bytes,
                    checked((int)secondOffset),
                    signedContent,
                    checked((int)firstLength),
                    checked((int)secondLength));

                var cms = new SignedCms(new ContentInfo(signedContent), detached: true);
                cms.Decode(cmsBytes);
                cms.CheckSignature(verifySignatureOnly: true);

                var signer = cms.SignerInfos.Count > 0
                    ? cms.SignerInfos[0].Certificate
                    : null;
                var signerName = signer?.GetNameInfo(X509NameType.SimpleName, false)
                    ?? PdfSyntax.ReadLiteralEntry(objectText, "/Name")
                    ?? "Unknown signer";
                var signingDate = PdfSyntax.ReadLiteralEntry(objectText, "/M") ?? "Date not recorded";

                var chainTrusted = false;
                if (signer is not null)
                {
                    using var chain = new X509Chain();
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                    chainTrusted = chain.Build(signer);
                }

                results.Add(new PdfSignatureInfo(
                    signerName,
                    signingDate,
                    chainTrusted
                        ? "Valid · Signature and certificate chain verified"
                        : "Signature intact · Certificate chain is not trusted on this PC",
                    true));
            }
            catch (Exception ex)
            {
                results.Add(new PdfSignatureInfo(
                    PdfSyntax.ReadLiteralEntry(source, "/Name") ?? "Unknown signer",
                    "Date unavailable",
                    "Invalid or unreadable signature · " + ex.Message,
                    false));
            }
        }

        return results;
    }

    private static string BuildAppearanceContent(
        string signerName,
        DateTime signingDate,
        double width,
        double height)
    {
        var title = PdfSyntax.ToPdfLiteral("PPS · Digitally signed");
        var signer = PdfSyntax.ToPdfLiteral("Signed by: " + PdfSyntax.Truncate(signerName, 48));
        var date = PdfSyntax.ToPdfLiteral("Date: " + signingDate.ToString("dd MMM yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture));
        var content = new StringBuilder();
        content.Append("q\n0.94 0.96 0.99 rg\n0.06 0.11 0.19 RG\n1 w\n");
        content.Append($"0 0 {PdfSyntax.Format(width)} {PdfSyntax.Format(height)} re B\n");
        content.Append("0.06 0.11 0.19 rg\nBT\n/F1 9 Tf\n10 ");
        content.Append(PdfSyntax.Format(height - 16));
        content.Append(" Td\n(").Append(title).Append(") Tj\n");
        content.Append("/F1 7 Tf\n0 -12 Td\n(").Append(signer).Append(") Tj\n");
        content.Append("0 -10 Td\n(").Append(date).Append(") Tj\nET\nQ\n");
        return content.ToString();
    }

    private static string BuildAppearanceStream(string content, double width, double height)
    {
        var data = Encoding.ASCII.GetBytes(content);
        return
            $"<< /Type /XObject /Subtype /Form /FormType 1 /BBox [0 0 {PdfSyntax.Format(width)} {PdfSyntax.Format(height)}] " +
            "/Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> " +
            $"/Length {data.Length} >>\nstream\n{content}endstream";
    }

    private static class PdfSyntax
    {
        public static void WriteAscii(Stream stream, string value)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
        }

        public static int FindAscii(byte[] source, byte[] value, int start = 0)
        {
            for (var i = Math.Max(0, start); i <= source.Length - value.Length; i++)
            {
                var matched = true;
                for (var j = 0; j < value.Length; j++)
                {
                    if (source[i + j] == value[j]) continue;
                    matched = false;
                    break;
                }
                if (matched) return i;
            }
            return -1;
        }

        public static string ReadLastTrailer(string source)
        {
            var previousXref = ReadLastStartXref(source);
            if (previousXref < 0 || previousXref >= source.Length)
                throw new InvalidDataException("The PDF cross-reference trailer could not be located.");

            var trailerStart = source.LastIndexOf("trailer", StringComparison.Ordinal);
            // A classic xref table stores its trailer after the xref offset. An
            // xref stream stores the trailer keys inside the indirect stream
            // object at startxref; in an incrementally updated PDF an older
            // classic trailer can still exist earlier in the file.
            if (trailerStart >= previousXref)
            {
                var dictionaryStart = source.IndexOf("<<", trailerStart, StringComparison.Ordinal);
                if (dictionaryStart >= 0)
                    return ReadDictionaryAt(source, dictionaryStart);
            }

            var streamDictionaryStart = source.IndexOf("<<", checked((int)previousXref), StringComparison.Ordinal);
            if (streamDictionaryStart < 0)
                throw new InvalidDataException("The PDF cross-reference stream dictionary could not be located.");
            return ReadDictionaryAt(source, streamDictionaryStart);
        }

        public static long ReadLastStartXref(string source)
        {
            var matches = Regex.Matches(source, @"startxref\s+(\d+)", RegexOptions.CultureInvariant);
            if (matches.Count == 0)
                throw new InvalidDataException("The PDF startxref marker is missing.");
            return long.Parse(matches[^1].Groups[1].Value, CultureInfo.InvariantCulture);
        }

        public static string ReadIndirectDictionary(string source, int number, int generation)
        {
            var marker = $"{number} {generation} obj";
            var searchFrom = 0;
            while (true)
            {
                var objectStart = source.IndexOf(marker, searchFrom, StringComparison.Ordinal);
                if (objectStart < 0)
                    throw new InvalidDataException($"PDF object {marker} could not be found.");
                var bodyStart = objectStart + marker.Length;
                SkipWhiteSpace(source, ref bodyStart);
                if (bodyStart + 1 < source.Length && source[bodyStart] == '<' && source[bodyStart + 1] == '<')
                    return ReadDictionaryAt(source, bodyStart);
                searchFrom = objectStart + marker.Length;
            }
        }

        public static string ResolveDictionary(string source, string value)
        {
            var trimmed = value.Trim();
            if (trimmed.StartsWith("<<", StringComparison.Ordinal))
                return ReadDictionaryAt(trimmed, 0);
            var reference = ParseReference(trimmed);
            return ReadIndirectDictionary(source, reference.Number, reference.Generation);
        }

        public static string ReadArrayContents(string source, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var trimmed = value.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
                return trimmed[1..FindMatchingArrayEnd(trimmed, 0)];
            var reference = ParseReference(trimmed);
            var marker = $"{reference.Number} {reference.Generation} obj";
            var objectStart = source.IndexOf(marker, StringComparison.Ordinal);
            if (objectStart < 0)
                throw new InvalidDataException($"PDF array object {marker} could not be found.");
            var arrayStart = source.IndexOf('[', objectStart + marker.Length);
            if (arrayStart < 0)
                throw new InvalidDataException("The referenced PDF array object has no array value.");
            var arrayEnd = FindMatchingArrayEnd(source, arrayStart);
            return source.Substring(arrayStart + 1, arrayEnd - arrayStart - 1);
        }

        public static string? GetEntryValue(string dictionary, string key)
        {
            var range = FindEntryRange(dictionary, key);
            return range is null ? null : dictionary.Substring(range.Value.Start, range.Value.End - range.Value.Start).Trim();
        }

        public static int ReadIntegerEntry(string dictionary, string key)
        {
            var value = GetEntryValue(dictionary, key);
            if (value is null || !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
                throw new InvalidDataException($"The PDF trailer entry {key} is missing or invalid.");
            return result;
        }

        public static string UpsertDictionaryEntry(string dictionary, string key, string value)
        {
            var range = FindEntryRange(dictionary, key);
            if (range is not null)
                return dictionary[..range.Value.Start] + value + dictionary[range.Value.End..];
            var end = dictionary.LastIndexOf(">>", StringComparison.Ordinal);
            if (end < 0)
                throw new InvalidDataException("A PDF dictionary has no closing delimiter.");
            return dictionary.Insert(end, $" {key} {value} ");
        }

        public static (int Number, int Generation) ParseReference(string value)
        {
            var match = Regex.Match(value, @"^\s*(\d+)\s+(\d+)\s+R\s*$", RegexOptions.CultureInvariant);
            if (!match.Success)
                throw new InvalidDataException("A PDF indirect object reference is malformed.");
            return (
                int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
        }

        public static string? ReadLiteralEntry(string source, string key)
        {
            var range = FindEntryRange(source, key);
            if (range is null) return null;
            var value = source.Substring(range.Value.Start, range.Value.End - range.Value.Start).Trim();
            if (!value.StartsWith("(", StringComparison.Ordinal) || !value.EndsWith(")", StringComparison.Ordinal))
                return value;
            var inner = value[1..^1];
            var builder = new StringBuilder();
            for (var i = 0; i < inner.Length; i++)
            {
                if (inner[i] == '\\' && i + 1 < inner.Length)
                {
                    i++;
                    builder.Append(inner[i] switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '(' => '(',
                        ')' => ')',
                        '\\' => '\\',
                        _ => inner[i]
                    });
                }
                else
                {
                    builder.Append(inner[i]);
                }
            }
            return builder.ToString();
        }

        public static string ToPdfLiteral(string value)
        {
            var ascii = new string((value ?? string.Empty).Select(ch =>
                ch is >= ' ' and <= '~' ? ch : '?').ToArray());
            return ascii.Replace("\\", "\\\\", StringComparison.Ordinal)
                        .Replace("(", "\\(", StringComparison.Ordinal)
                        .Replace(")", "\\)", StringComparison.Ordinal);
        }

        public static string Truncate(string value, int maxLength) =>
            value.Length <= maxLength ? value : value[..Math.Max(0, maxLength - 1)] + "…";

        public static string Format(double value) =>
            value.ToString("0.##", CultureInfo.InvariantCulture);

        public static int ReadDerSequenceLength(byte[] data)
        {
            if (data.Length < 2 || data[0] != 0x30)
                throw new InvalidDataException("The signature Contents value is not a DER sequence.");
            var firstLength = data[1];
            if ((firstLength & 0x80) == 0)
                return 2 + firstLength;
            var lengthBytes = firstLength & 0x7F;
            if (lengthBytes is < 1 or > 4 || data.Length < 2 + lengthBytes)
                throw new InvalidDataException("The CMS length header is malformed.");
            var contentLength = 0;
            for (var i = 0; i < lengthBytes; i++)
                contentLength = checked((contentLength << 8) | data[2 + i]);
            return checked(2 + lengthBytes + contentLength);
        }

        private static (int Start, int End)? FindEntryRange(string dictionary, string key)
        {
            var start = dictionary.IndexOf("<<", StringComparison.Ordinal);
            if (start < 0) return null;
            var index = start + 2;
            var depth = 1;
            while (index < dictionary.Length)
            {
                SkipWhiteSpace(dictionary, ref index);
                if (index + 1 < dictionary.Length && dictionary[index] == '<' && dictionary[index + 1] == '<')
                {
                    index = FindMatchingDictionaryEnd(dictionary, index) + 2;
                    continue;
                }
                if (index + 1 < dictionary.Length && dictionary[index] == '>' && dictionary[index + 1] == '>')
                {
                    depth--;
                    if (depth == 0) return null;
                    index += 2;
                    continue;
                }
                if (dictionary[index] == '(')
                {
                    index = SkipLiteral(dictionary, index);
                    continue;
                }
                if (dictionary[index] == '[')
                {
                    index = FindMatchingArrayEnd(dictionary, index) + 1;
                    continue;
                }
                if (dictionary[index] == '<')
                {
                    var hexEnd = dictionary.IndexOf('>', index + 1);
                    index = hexEnd < 0 ? dictionary.Length : hexEnd + 1;
                    continue;
                }

                var keyStart = index;
                if (dictionary[index] == '/')
                    index++;
                while (index < dictionary.Length && !IsDelimiter(dictionary[index]))
                    index++;

                if (index == keyStart || index == keyStart + 1 && dictionary[keyStart] == '/')
                {
                    index++;
                    continue;
                }

                var token = dictionary.Substring(keyStart, index - keyStart);
                if (!token.StartsWith("/", StringComparison.Ordinal))
                    continue;

                SkipWhiteSpace(dictionary, ref index);
                var valueStart = index;
                index = SkipValue(dictionary, index);
                if (string.Equals(token, key, StringComparison.Ordinal))
                    return (valueStart, index);
            }
            return null;
        }

        private static int SkipValue(string source, int index)
        {
            SkipWhiteSpace(source, ref index);
            if (index >= source.Length) return index;
            if (index + 1 < source.Length && source[index] == '<' && source[index + 1] == '<')
                return FindMatchingDictionaryEnd(source, index) + 2;
            if (source[index] == '[')
                return FindMatchingArrayEnd(source, index) + 1;
            if (source[index] == '(')
                return SkipLiteral(source, index);
            if (source[index] == '<')
            {
                var end = source.IndexOf('>', index + 1);
                return end < 0 ? source.Length : end + 1;
            }

            var tokenStart = index;
            while (index < source.Length && !IsDelimiter(source[index]))
                index++;
            var token = source.Substring(tokenStart, index - tokenStart);
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                var secondStart = index;
                SkipWhiteSpace(source, ref secondStart);
                var secondEnd = secondStart;
                while (secondEnd < source.Length && !IsDelimiter(source[secondEnd]))
                    secondEnd++;
                if (int.TryParse(source.Substring(secondStart, secondEnd - secondStart), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    var thirdStart = secondEnd;
                    SkipWhiteSpace(source, ref thirdStart);
                    if (source.AsSpan(thirdStart).StartsWith("R", StringComparison.Ordinal))
                        return thirdStart + 1;
                }
            }
            return index;
        }

        private static string ReadDictionaryAt(string source, int start)
        {
            var end = FindMatchingDictionaryEnd(source, start);
            return source.Substring(start, end - start + 2);
        }

        private static int FindMatchingDictionaryEnd(string source, int start)
        {
            var depth = 0;
            var index = start;
            while (index + 1 < source.Length)
            {
                if (source[index] == '(')
                {
                    index = SkipLiteral(source, index);
                    continue;
                }
                if (source[index] == '%' )
                {
                    while (index < source.Length && source[index] is not '\r' and not '\n') index++;
                    continue;
                }
                if (source[index] == '<' && source[index + 1] == '<')
                {
                    depth++;
                    index += 2;
                    continue;
                }
                if (source[index] == '>' && source[index + 1] == '>')
                {
                    depth--;
                    if (depth == 0) return index;
                    index += 2;
                    continue;
                }
                if (source[index] == '<')
                {
                    var hexEnd = source.IndexOf('>', index + 1);
                    index = hexEnd < 0 ? source.Length : hexEnd + 1;
                    continue;
                }
                index++;
            }
            throw new InvalidDataException("A PDF dictionary is not terminated.");
        }

        private static int FindMatchingArrayEnd(string source, int start)
        {
            var depth = 0;
            var index = start;
            while (index < source.Length)
            {
                if (source[index] == '(')
                {
                    index = SkipLiteral(source, index);
                    continue;
                }
                if (source[index] == '%' )
                {
                    while (index < source.Length && source[index] is not '\r' and not '\n') index++;
                    continue;
                }
                if (source[index] == '[')
                    depth++;
                else if (source[index] == ']')
                {
                    depth--;
                    if (depth == 0) return index;
                }
                else if (source[index] == '<')
                {
                    if (index + 1 < source.Length && source[index + 1] == '<')
                        index = FindMatchingDictionaryEnd(source, index) + 1;
                    else
                    {
                        var hexEnd = source.IndexOf('>', index + 1);
                        index = hexEnd < 0 ? source.Length : hexEnd;
                    }
                }
                index++;
            }
            throw new InvalidDataException("A PDF array is not terminated.");
        }

        private static int SkipLiteral(string source, int start)
        {
            var depth = 0;
            for (var i = start; i < source.Length; i++)
            {
                if (source[i] == '\\')
                {
                    i++;
                    continue;
                }
                if (source[i] == '(') depth++;
                else if (source[i] == ')')
                {
                    depth--;
                    if (depth == 0) return i + 1;
                }
            }
            return source.Length;
        }

        private static void SkipWhiteSpace(string source, ref int index)
        {
            while (index < source.Length)
            {
                if (char.IsWhiteSpace(source[index]) || source[index] == '\0')
                {
                    index++;
                    continue;
                }
                if (source[index] == '%')
                {
                    while (index < source.Length && source[index] is not '\r' and not '\n') index++;
                    continue;
                }
                break;
            }
        }

        private static bool IsDelimiter(char value) =>
            char.IsWhiteSpace(value) || value is '(' or ')' or '<' or '>' or '[' or ']' or '/' or '%';
    }
}
