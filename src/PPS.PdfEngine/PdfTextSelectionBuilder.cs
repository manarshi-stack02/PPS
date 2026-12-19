using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PPS.PdfEngine;

/// <summary>
/// Rectangle in page-render pixel coordinates.
/// </summary>
public readonly record struct PdfTextSelectionRegion(
    double Left,
    double Top,
    double Right,
    double Bottom)
{
    public PdfTextSelectionRegion Normalize() => new(
        Math.Min(Left, Right),
        Math.Min(Top, Bottom),
        Math.Max(Left, Right),
        Math.Max(Top, Bottom));
}

/// <summary>
/// Geometry-based extraction of digital PDF text selected with a mouse drag.
/// </summary>
public static class PdfTextSelectionBuilder
{
    public static IReadOnlyList<PdfTextCharacter> Select(
        IEnumerable<PdfTextCharacter> characters,
        PdfTextSelectionRegion region)
    {
        ArgumentNullException.ThrowIfNull(characters);
        var bounds = region.Normalize();

        if (bounds.Right - bounds.Left < 1 || bounds.Bottom - bounds.Top < 1)
            return Array.Empty<PdfTextCharacter>();

        return characters
            .Where(character =>
                character.Right >= bounds.Left &&
                character.Left <= bounds.Right &&
                character.Bottom >= bounds.Top &&
                character.Top <= bounds.Bottom)
            .OrderBy(character => character.Top)
            .ThenBy(character => character.Left)
            .ToArray();
    }

    public static string BuildText(IReadOnlyList<PdfTextCharacter> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if (characters.Count == 0)
            return string.Empty;

        var lines = new List<List<PdfTextCharacter>>();

        foreach (var character in characters.OrderBy(item => item.Top).ThenBy(item => item.Left))
        {
            var height = Math.Max(1, character.Bottom - character.Top);
            var tolerance = Math.Max(3, height * 0.30);
            var matchingLine = lines
                .Select((line, index) => new
                {
                    Index = index,
                    Baseline = line.Average(item => item.Bottom),
                    Height = line.Average(item => Math.Max(1, item.Bottom - item.Top))
                })
                .Where(line => Math.Abs(line.Baseline - character.Bottom) <=
                               Math.Max(tolerance, line.Height * 0.30))
                .OrderBy(line => Math.Abs(line.Baseline - character.Bottom))
                .FirstOrDefault();

            if (matchingLine == null)
                lines.Add([character]);
            else
                lines[matchingLine.Index].Add(character);
        }

        var output = new StringBuilder();
        foreach (var line in lines.OrderBy(items => items.Min(item => item.Top)))
        {
            var ordered = line.OrderBy(item => item.Left).ToArray();
            PdfTextCharacter? previous = null;

            foreach (var character in ordered)
            {
                if (previous != null)
                {
                    if (char.IsWhiteSpace(previous.Value.Value))
                    {
                        // The preceding whitespace character already separates words.
                    }
                    else if (char.IsWhiteSpace(character.Value))
                    {
                        // Preserve PDFium's explicit whitespace.
                    }
                    else
                    {
                        var previousHeight = Math.Max(1, previous.Bottom - previous.Top);
                        var gap = character.Left - previous.Right;
                        var wordGap = Math.Max(3.5, previousHeight * 0.28);

                        if (gap > wordGap && !IsClosingPunctuation(character.Value))
                            output.Append(' ');
                    }
                }

                output.Append(character.Value);
                previous = character;
            }

            output.AppendLine();
        }

        return output.ToString().TrimEnd();
    }

    private static bool IsClosingPunctuation(char value) =>
        value is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '}' or '\u2019' or '\u201D';
}
