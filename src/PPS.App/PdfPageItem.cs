using System;
namespace PPS.App;
public sealed class PdfPageItem
{
    public int PageNumber { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public PdfPageItem(int pageNumber,int pixelWidth,int pixelHeight)
    { PageNumber=pageNumber; PixelWidth=Math.Max(1,pixelWidth); PixelHeight=Math.Max(1,pixelHeight); }
}