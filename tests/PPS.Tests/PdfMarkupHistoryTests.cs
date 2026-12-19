using System;
using System.Linq;
using PPS.PdfEngine;

namespace PPS.Tests;

public class PdfMarkupHistoryTests
{
    [Fact]
    public void UndoAndRedoRestoreAnnotationSnapshots()
    {
        var history = new PdfMarkupHistory();
        var highlight = new PdfMarkup(
            1, PdfMarkupKind.Highlight, 10, 10, 100, 12,
            Array.Empty<PdfMarkupPoint>());
        var cover = new PdfMarkup(
            1, PdfMarkupKind.Cover, 20, 30, 40, 50,
            Array.Empty<PdfMarkupPoint>());

        var empty = Array.Empty<PdfMarkup>();
        var withHighlight = new[] { highlight };
        var withBoth = new[] { highlight, cover };

        history.RecordBeforeChange(empty);
        history.RecordBeforeChange(withHighlight);

        var undone = history.Undo(withBoth);
        Assert.NotNull(undone);
        Assert.Single(undone);
        Assert.Equal(PdfMarkupKind.Highlight, undone[0].Kind);
        Assert.True(history.CanRedo);

        var redone = history.Redo(undone);
        Assert.NotNull(redone);
        Assert.Equal(2, redone.Count);
        Assert.Equal(PdfMarkupKind.Cover, redone[1].Kind);
        Assert.False(history.CanRedo);
        Assert.True(history.CanUndo);
    }

    [Fact]
    public void NewAnnotationAfterUndoClearsRedoBranch()
    {
        var history = new PdfMarkupHistory();
        var first = new PdfMarkup(
            1, PdfMarkupKind.Highlight, 0, 0, 20, 8,
            Array.Empty<PdfMarkupPoint>());
        var second = new PdfMarkup(
            1, PdfMarkupKind.Cover, 5, 5, 10, 10,
            Array.Empty<PdfMarkupPoint>());

        history.RecordBeforeChange(Array.Empty<PdfMarkup>());
        var stateWithFirst = new[] { first };
        history.Undo(stateWithFirst);

        Assert.True(history.CanRedo);

        history.RecordBeforeChange(Array.Empty<PdfMarkup>());
        Assert.False(history.CanRedo);

        var stateWithSecond = new[] { second };
        var undo = history.Undo(stateWithSecond);
        Assert.Empty(undo!);
    }

    [Fact]
    public void HistoryDeepCopiesPointCollectionsAndHonoursCapacity()
    {
        var history = new PdfMarkupHistory(capacity: 2);
        var points = new System.Collections.Generic.List<PdfMarkupPoint>
        {
            new(1, 1),
            new(2, 2)
        };
        var markup = new PdfMarkup(1, PdfMarkupKind.Pen, 0, 0, 0, 0, points);

        history.RecordBeforeChange(new[] { markup });
        points.Add(new PdfMarkupPoint(3, 3));

        var current = Array.Empty<PdfMarkup>();
        var undo = history.Undo(current);

        Assert.NotNull(undo);
        Assert.Equal(2, undo[0].Points.Count);

        history.RecordBeforeChange(current);
        history.RecordBeforeChange(current);
        history.RecordBeforeChange(current);
        Assert.Equal(2, history.UndoCount);
    }
}
