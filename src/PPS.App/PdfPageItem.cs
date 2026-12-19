using System;

namespace PPS.App;

public sealed class PdfPageItem
{
    public int PageNumber { get; }
    public int SourcePixelWidth { get; }
    public int SourcePixelHeight { get; }
    public int RotationDegrees { get; }
    public int PixelWidth => RotationDegrees is 90 or 270 ? SourcePixelHeight : SourcePixelWidth;
    public int PixelHeight => RotationDegrees is 90 or 270 ? SourcePixelWidth : SourcePixelHeight;

    public PdfPageItem(int pageNumber, int sourcePixelWidth, int sourcePixelHeight, int rotationDegrees = 0)
    {
        PageNumber = pageNumber;
        SourcePixelWidth = Math.Max(1, sourcePixelWidth);
        SourcePixelHeight = Math.Max(1, sourcePixelHeight);

        rotationDegrees %= 360;
        if (rotationDegrees < 0)
            rotationDegrees += 360;

        if (rotationDegrees % 90 != 0)
            throw new ArgumentOutOfRangeException(nameof(rotationDegrees));

        RotationDegrees = rotationDegrees;
    }
}
