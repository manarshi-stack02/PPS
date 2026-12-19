using PPS.PdfEngine;

namespace PPS.Tests;

public class PdfTextSelectionBuilderTests
{
    [Fact]
    public void SelectsOnlyCharactersIntersectingDragRectangle()
    {
        var characters = new[]
        {
            new PdfTextCharacter('A', 10, 10, 18, 22),
            new PdfTextCharacter('B', 19, 10, 27, 22),
            new PdfTextCharacter('C', 50, 10, 58, 22)
        };

        var selected = PdfTextSelectionBuilder.Select(
            characters,
            new PdfTextSelectionRegion(9, 9, 30, 24));

        Assert.Equal(new[] { 'A', 'B' }, selected.Select(character => character.Value));
    }

    [Fact]
    public void ReconstructsWordsAndLinesFromCharacterBounds()
    {
        var characters = new[]
        {
            new PdfTextCharacter('W', 10, 10, 20, 22),
            new PdfTextCharacter('o', 21, 10, 29, 22),
            new PdfTextCharacter('r', 30, 10, 35, 22),
            new PdfTextCharacter('d', 36, 10, 44, 22),
            new PdfTextCharacter('2', 58, 10, 66, 22),
            new PdfTextCharacter('2', 10, 30, 18, 42)
        };

        var text = PdfTextSelectionBuilder.BuildText(characters);

        Assert.Equal($"Word 2{System.Environment.NewLine}2", text);
    }

    [Fact]
    public void NormalizesReverseDragCoordinates()
    {
        var selected = PdfTextSelectionBuilder.Select(
            new[] { new PdfTextCharacter('X', 10, 10, 20, 20) },
            new PdfTextSelectionRegion(25, 25, 5, 5));

        Assert.Single(selected);
    }
}
