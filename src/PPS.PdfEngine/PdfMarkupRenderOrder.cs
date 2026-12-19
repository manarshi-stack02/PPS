using System;
using System.Collections.Generic;
using System.Linq;

namespace PPS.PdfEngine;

/// <summary>
/// Shared stacking order for viewer and exported PDF markups.
/// Highlights stay below pen strokes, and cover geometry always renders last,
/// regardless of the order in which the user originally created the objects.
/// </summary>
public static class PdfMarkupRenderOrder
{
    public static IEnumerable<PdfMarkup> Order(IEnumerable<PdfMarkup> markups)
    {
        ArgumentNullException.ThrowIfNull(markups);

        return markups
            .Select((markup, index) => new
            {
                Markup = markup,
                OriginalIndex = index,
                Layer = GetLayer(markup.Kind)
            })
            .OrderBy(item => item.Layer)
            .ThenBy(item => item.OriginalIndex)
            .Select(item => item.Markup);
    }

    private static int GetLayer(PdfMarkupKind kind) => kind switch
    {
        PdfMarkupKind.Highlight => 0,
        PdfMarkupKind.Pen => 1,
        PdfMarkupKind.Cover or PdfMarkupKind.CoverPen => 2,
        _ => 1
    };
}
