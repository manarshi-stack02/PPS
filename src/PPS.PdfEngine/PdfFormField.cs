namespace PPS.PdfEngine;

public enum PdfFormFieldKind
{
    TextBox,
    CheckBox,
    RadioButton,
    ComboBox
}

public sealed record PdfFormOption(string Label, string Value);

/// <summary>
/// One visible widget for an AcroForm field. Coordinates use PDF points
/// measured from the unrotated page's top-left corner.
/// </summary>
public sealed record PdfFormField(
    int PageNumber,
    string Name,
    PdfFormFieldKind Kind,
    double X,
    double Y,
    double Width,
    double Height,
    string Value,
    string ExportValue,
    bool IsReadOnly,
    bool IsRequired,
    IReadOnlyList<PdfFormOption> Options);
