using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;

namespace PPS.PdfEngine;

/// <summary>
/// Reads document outlines and link annotations through the PDFsharp library
/// already used by PPS. This service does not modify the source PDF.
/// </summary>
internal static class PdfNavigationMetadataService
{
    public static PdfNavigationMetadata Read(string filePath, string? password)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A PDF file path is required.", nameof(filePath));
        if (!File.Exists(filePath))
            throw new FileNotFoundException("The PDF file could not be found.", filePath);

        using var document = password is null
            ? PdfReader.Open(filePath, PdfDocumentOpenMode.ReadOnly)
            : PdfReader.Open(filePath, password, PdfDocumentOpenMode.ReadOnly);

        var outlines = document.Outlines
            .Select(item => ReadOutline(document, item))
            .ToArray();

        var linksByPage = new Dictionary<int, IReadOnlyList<PdfPageLink>>();

        for (var pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            var page = document.Pages[pageIndex];
            var pageNumber = pageIndex + 1;
            var pageHeight = page.PointHeight;
            var links = new List<PdfPageLink>();

            if (page.HasAnnotations)
            {
                foreach (var annotation in page.Annotations)
                {
                    if (annotation is not PdfLinkAnnotation link)
                        continue;

                    var rectangle = link.Rectangle;
                    var x = Math.Min(rectangle.X1, rectangle.X2);
                    var right = Math.Max(rectangle.X1, rectangle.X2);
                    var top = pageHeight - Math.Max(rectangle.Y1, rectangle.Y2);
                    var bottom = pageHeight - Math.Min(rectangle.Y1, rectangle.Y2);

                    var action = link.Elements.GetDictionary(PdfLinkAnnotation.Keys.A);
                    var actionType = action?.Elements.GetName("/S") ?? string.Empty;
                    string? externalUri = null;
                    int? destinationPage = null;

                    if (string.Equals(actionType, "/URI", StringComparison.Ordinal))
                    {
                        var value = action!.Elements.GetString("/URI");
                        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                            (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                             uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
                        {
                            externalUri = uri.AbsoluteUri;
                        }
                    }
                    else
                    {
                        var destination = link.Elements.GetValue(PdfLinkAnnotation.Keys.Dest);
                        if (string.Equals(actionType, "/GoTo", StringComparison.Ordinal))
                            destination = action!.Elements.GetValue("/D");

                        destinationPage = ResolveDestinationPage(document, destination);
                    }

                    if (externalUri is null && destinationPage is null)
                        continue;

                    var width = right - x;
                    var height = bottom - top;
                    if (width <= 0 || height <= 0)
                        continue;

                    links.Add(new PdfPageLink(
                        x,
                        top,
                        width,
                        height,
                        externalUri,
                        destinationPage));
                }
            }

            linksByPage[pageNumber] = links;
        }

        return new PdfNavigationMetadata(outlines, linksByPage);
    }

    private static PdfOutlineEntry ReadOutline(PdfDocument document, PdfOutline outline)
    {
        var pageNumber = ResolveOutlinePage(document, outline.DestinationPage);
        var children = outline.Outlines
            .Select(child => ReadOutline(document, child))
            .ToArray();

        return new PdfOutlineEntry(
            string.IsNullOrWhiteSpace(outline.Title) ? "Untitled section" : outline.Title.Trim(),
            pageNumber,
            children);
    }

    private static int ResolveOutlinePage(PdfDocument document, PdfPage? destinationPage)
    {
        if (destinationPage?.Reference is not { } destinationReference)
            return 0;

        for (var pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            if (Equals(document.Pages[pageIndex].Reference, destinationReference))
                return pageIndex + 1;
        }

        return 0;
    }

    private static int? ResolveDestinationPage(PdfDocument document, PdfItem? destination)
    {
        if (destination is not PdfArray destinationArray || destinationArray.Elements.Count == 0)
            return null;

        var destinationReference = destinationArray.Elements.GetReference(0);
        if (destinationReference is null)
            return null;

        for (var pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            if (Equals(document.Pages[pageIndex].Reference, destinationReference))
                return pageIndex + 1;
        }

        return null;
    }
}
