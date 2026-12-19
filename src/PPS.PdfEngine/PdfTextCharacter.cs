namespace PPS.PdfEngine;

/// <summary>
/// A selectable PDF character and its page-relative pixel bounds at the
/// PdfDocumentSession zoom level.
/// </summary>
public sealed record PdfTextCharacter(
    char Value,
    int Left,
    int Top,
    int Right,
    int Bottom);
