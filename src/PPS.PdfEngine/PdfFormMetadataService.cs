using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;

namespace PPS.PdfEngine;

/// <summary>
/// Reads and writes the AcroForm field/widget dictionaries used by standard PDFs.
/// Values are written to the field dictionaries while all existing page annotations
/// and widget dictionaries are retained.
/// </summary>
internal static class PdfFormMetadataService
{
    private sealed record WidgetField(
        PdfDictionary TerminalField,
        PdfDictionary Widget,
        string Name,
        string FieldType,
        int Flags,
        string Value,
        string ExportValue,
        IReadOnlyList<PdfFormOption> Options);

    public static IReadOnlyList<PdfFormField> Read(
        string filePath,
        string? password)
    {
        using var document = password is null
            ? PdfReader.Open(filePath, PdfDocumentOpenMode.Import)
            : PdfReader.Open(filePath, password, PdfDocumentOpenMode.Import);

        var fields = new List<PdfFormField>();

        for (var pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            var page = document.Pages[pageIndex];
            if (!page.HasAnnotations)
                continue;

            foreach (PdfAnnotation annotation in page.Annotations)
            {
                if (!string.Equals(
                        annotation.Elements.GetName("/Subtype"),
                        "/Widget",
                        StringComparison.Ordinal))
                    continue;

                var descriptor = ReadWidgetField(annotation);
                if (descriptor is null)
                    continue;

                var rectangle = annotation.Rectangle;
                var pageHeight = page.Height.Point;
                var left = Math.Min(rectangle.X1, rectangle.X2);
                var right = Math.Max(rectangle.X1, rectangle.X2);
                var top = pageHeight - Math.Max(rectangle.Y1, rectangle.Y2);
                var bottom = pageHeight - Math.Min(rectangle.Y1, rectangle.Y2);

                if (right - left < 1 || bottom - top < 1)
                    continue;

                var kind = descriptor.FieldType switch
                {
                    "/Tx" => PdfFormFieldKind.TextBox,
                    "/Ch" => PdfFormFieldKind.ComboBox,
                    "/Btn" when (descriptor.Flags & (1 << 15)) != 0 =>
                        PdfFormFieldKind.RadioButton,
                    "/Btn" when (descriptor.Flags & (1 << 16)) == 0 =>
                        PdfFormFieldKind.CheckBox,
                    _ => (PdfFormFieldKind?)null
                };

                if (kind is null)
                    continue;

                fields.Add(new PdfFormField(
                    pageIndex + 1,
                    descriptor.Name,
                    kind.Value,
                    left,
                    top,
                    right - left,
                    bottom - top,
                    descriptor.Value,
                    descriptor.ExportValue,
                    (descriptor.Flags & 1) != 0,
                    (descriptor.Flags & 2) != 0,
                    descriptor.Options));
            }
        }

        return fields;
    }

    public static void ApplyValues(
        PdfDocument document,
        IReadOnlyDictionary<string, string>? values)
    {
        if (values is null || values.Count == 0)
            return;

        var widgets = new List<WidgetField>();
        foreach (PdfPage page in document.Pages)
        {
            if (!page.HasAnnotations)
                continue;

            foreach (PdfAnnotation annotation in page.Annotations)
            {
                if (!string.Equals(
                        annotation.Elements.GetName("/Subtype"),
                        "/Widget",
                        StringComparison.Ordinal))
                    continue;

                var field = ReadWidgetField(annotation);
                if (field is not null && values.ContainsKey(field.Name))
                    widgets.Add(field);
            }
        }

        foreach (var group in widgets.GroupBy(widget => widget.Name, StringComparer.Ordinal))
        {
            if (!values.TryGetValue(group.Key, out var value))
                continue;

            var first = group.First();
            if (first.FieldType == "/Btn")
            {
                var selectedState = string.IsNullOrWhiteSpace(value) ||
                                    value.Equals("Off", StringComparison.OrdinalIgnoreCase)
                    ? "/Off"
                    : NormalizePdfName(value);

                first.TerminalField.Elements.SetName("/V", selectedState);
                foreach (var widget in group)
                {
                    var onState = NormalizePdfName(widget.ExportValue);
                    widget.Widget.Elements.SetName(
                        "/AS",
                        selectedState != "/Off" &&
                        string.Equals(onState, selectedState, StringComparison.Ordinal)
                            ? onState
                            : "/Off");
                }
            }
            else
            {
                first.TerminalField.Elements.SetString("/V", value ?? string.Empty);
            }
        }

        var acroForm = document.Internals.Catalog.Elements.GetDictionary("/AcroForm");
        if (acroForm is not null)
            acroForm.Elements.SetBoolean("/NeedAppearances", true);
    }

    private static WidgetField? ReadWidgetField(PdfDictionary widget)
    {
        var chain = new List<PdfDictionary> { widget };
        var current = widget;
        while (current.Elements.GetDictionary("/Parent") is { } parent &&
               !chain.Contains(parent))
        {
            chain.Add(parent);
            current = parent;
        }

        var nameParts = chain
            .AsEnumerable()
            .Reverse()
            .Select(item => ReadPdfText(item.Elements.GetValue("/T")))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();

        var name = string.Join(".", nameParts);
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var terminalField = chain
            .Skip(1)
            .FirstOrDefault(item => !string.IsNullOrWhiteSpace(
                item.Elements.GetName("/FT")))
            ?? chain.Last();

        var fieldType = chain
            .Select(item => item.Elements.GetName("/FT"))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? string.Empty;

        if (fieldType is not ("/Tx" or "/Btn" or "/Ch"))
            return null;

        var flags = chain
            .Select(item => ReadInteger(item, "/Ff"))
            .FirstOrDefault(value => value != 0);

        var valueItem = chain
            .Select(item => item.Elements.GetValue("/V"))
            .FirstOrDefault(item => item is not null);
        var value = ReadPdfText(valueItem);

        var exportValue = ReadWidgetExportValue(widget, value);
        var options = fieldType == "/Ch"
            ? ReadOptions(chain)
            : Array.Empty<PdfFormOption>();

        return new WidgetField(
            terminalField,
            widget,
            name,
            fieldType,
            flags,
            value,
            exportValue,
            options);
    }

    private static int ReadInteger(PdfDictionary dictionary, string key)
    {
        try
        {
            return dictionary.Elements.GetInteger(key);
        }
        catch
        {
            return 0;
        }
    }

    private static string ReadPdfText(PdfItem? item)
    {
        return item switch
        {
            PdfString text => text.Value,
            PdfName name => name.Value.TrimStart('/'),
            _ => item?.ToString()?.Trim('(', ')') ?? string.Empty
        };
    }

    private static string ReadWidgetExportValue(PdfDictionary widget, string currentValue)
    {
        var appearance = widget.Elements.GetDictionary("/AP");
        var normal = appearance?.Elements.GetDictionary("/N");
        if (normal is not null)
        {
            var onValue = normal.Elements.Keys
                .Select(key => key.TrimStart('/'))
                .FirstOrDefault(key => !key.Equals("Off", StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(onValue))
                return onValue;
        }

        var appearanceState = widget.Elements.GetName("/AS");
        if (!string.IsNullOrWhiteSpace(appearanceState) && appearanceState != "/Off")
            return appearanceState.TrimStart('/');

        if (!string.IsNullOrWhiteSpace(currentValue) &&
            !currentValue.Equals("Off", StringComparison.OrdinalIgnoreCase))
            return currentValue.TrimStart('/');

        return "Yes";
    }

    private static IReadOnlyList<PdfFormOption> ReadOptions(
        IReadOnlyList<PdfDictionary> chain)
    {
        var optionArray = chain
            .Select(item => item.Elements.GetValue("/Opt"))
            .OfType<PdfArray>()
            .FirstOrDefault();

        if (optionArray is null)
            return Array.Empty<PdfFormOption>();

        var result = new List<PdfFormOption>();
        foreach (PdfItem item in optionArray.Elements)
        {
            if (item is PdfArray pair && pair.Elements.Count >= 2)
            {
                result.Add(new PdfFormOption(
                    ReadPdfText(pair.Elements[1]),
                    ReadPdfText(pair.Elements[0])));
            }
            else
            {
                var value = ReadPdfText(item);
                result.Add(new PdfFormOption(value, value));
            }
        }

        return result;
    }

    private static string NormalizePdfName(string value)
    {
        var normalized = value.Trim().TrimStart('/');
        return "/" + normalized;
    }
}
