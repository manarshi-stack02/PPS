using System;
using System.Collections.Generic;
using System.Linq;

namespace PPS.PdfEngine;

/// <summary>
/// Bounded snapshot history for PDF annotations. A new edit always invalidates
/// the redo branch; each snapshot deep-copies point collections.
/// </summary>
public sealed class PdfMarkupHistory
{
    public const int DefaultCapacity = 100;

    private readonly List<PdfMarkup[]> _undo = [];
    private readonly List<PdfMarkup[]> _redo = [];
    private readonly int _capacity;

    public PdfMarkupHistory(int capacity = DefaultCapacity)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    /// <summary>Records the current state immediately before a new edit.</summary>
    public void RecordBeforeChange(IReadOnlyList<PdfMarkup> current)
    {
        ArgumentNullException.ThrowIfNull(current);

        AddBounded(_undo, Clone(current));
        _redo.Clear();
    }

    /// <summary>Records a deep copy of the current state immediately before deletion.</summary>
    public void RecordBeforeDelete(IReadOnlyList<PdfMarkup> current)
    {
        RecordBeforeChange(current);
    }

    /// <summary>
    /// Records an already captured before-edit snapshot, for operations such
    /// as move/resize that commit only when the pointer is released.
    /// </summary>
    public void RecordSnapshot(IReadOnlyList<PdfMarkup> beforeEdit)
    {
        ArgumentNullException.ThrowIfNull(beforeEdit);

        AddBounded(_undo, Clone(beforeEdit));
        _redo.Clear();
    }

    /// <summary>Returns the previous state and saves the current state for Redo.</summary>
    public IReadOnlyList<PdfMarkup>? Undo(IReadOnlyList<PdfMarkup> current)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (!CanUndo)
            return null;

        AddBounded(_redo, Clone(current));
        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        return Clone(previous);
    }

    /// <summary>Returns the next state and saves the current state for Undo.</summary>
    public IReadOnlyList<PdfMarkup>? Redo(IReadOnlyList<PdfMarkup> current)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (!CanRedo)
            return null;

        AddBounded(_undo, Clone(current));
        var next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        return Clone(next);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    private void AddBounded(List<PdfMarkup[]> stack, PdfMarkup[] snapshot)
    {
        stack.Add(snapshot);
        if (stack.Count > _capacity)
            stack.RemoveAt(0);
    }

    private static PdfMarkup[] Clone(IEnumerable<PdfMarkup> markups) =>
        markups.Select(markup => markup with { Points = markup.Points.ToArray() }).ToArray();
}
