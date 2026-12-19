using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PPS.PdfEngine;

namespace PPS.App;

public partial class PdfPageViewport : UserControl
{
    public static readonly DependencyProperty OwnerProperty = DependencyProperty.Register(
        nameof(Owner),
        typeof(PdfDocumentView),
        typeof(PdfPageViewport),
        new PropertyMetadata(null));

    public static readonly DependencyProperty PageNumberProperty = DependencyProperty.Register(
        nameof(PageNumber),
        typeof(int),
        typeof(PdfPageViewport),
        new PropertyMetadata(0, PageNumberChanged));

    public PdfDocumentView? Owner
    {
        get => (PdfDocumentView?)GetValue(OwnerProperty);
        set => SetValue(OwnerProperty, value);
    }

    public int PageNumber
    {
        get => (int)GetValue(PageNumberProperty);
        set => SetValue(PageNumberProperty, value);
    }

    internal Border Frame => PageFrame;
    internal Canvas MarkupCanvas => AnnotationCanvas;
    internal Canvas SelectionLayer => SelectionCanvas;
    internal Canvas SearchHighlightLayer => SearchHighlightCanvas;
    internal PdfRenderedPage? RenderedPage { get; private set; }

    public PdfPageViewport()
    {
        InitializeComponent();
    }

    private static void PageNumberChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PdfPageViewport view && view.IsLoaded)
        {
            view.ClearRenderedPage();
            view.Owner?.PageViewportPageNumberChanged(
                view,
                e.OldValue is int oldPage ? oldPage : 0,
                e.NewValue is int newPage ? newPage : 0);
        }
    }

    private void Viewport_Loaded(object sender, RoutedEventArgs e) =>
        Owner?.RegisterPageViewport(this);

    private void Viewport_Unloaded(object sender, RoutedEventArgs e) =>
        Owner?.UnregisterPageViewport(this);

    private void PageFrame_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        Owner?.ActivatePageViewport(this);

    internal void SetRenderedPage(PdfRenderedPage page, int rotationDegrees)
    {
        RenderedPage = page;

        var bitmap = BitmapSource.Create(
            page.PixelWidth,
            page.PixelHeight,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            page.BgraPixels,
            page.Stride);
        bitmap.Freeze();

        PageImage.Width = page.PixelWidth;
        PageImage.Height = page.PixelHeight;
        AnnotationCanvas.Width = page.PixelWidth;
        AnnotationCanvas.Height = page.PixelHeight;
        SelectionCanvas.Width = page.PixelWidth;
        SelectionCanvas.Height = page.PixelHeight;
        SearchHighlightCanvas.Width = page.PixelWidth;
        SearchHighlightCanvas.Height = page.PixelHeight;
        LinkOverlay.Width = page.PixelWidth;
        LinkOverlay.Height = page.PixelHeight;

        rotationDegrees %= 360;
        if (rotationDegrees < 0)
            rotationDegrees += 360;

        PageLayer.RenderTransform = rotationDegrees == 0
            ? Transform.Identity
            : new RotateTransform(rotationDegrees);

        PageImage.Source = bitmap;
    }

    internal void SetLinks(IReadOnlyList<PdfPageLink> links, double zoom)
    {
        LinkOverlay.Children.Clear();
        var pixelScale = (96.0 * zoom) / 72.0;

        foreach (var link in links)
        {
            var hitArea = new Rectangle
            {
                Width = Math.Max(1, link.Width * pixelScale),
                Height = Math.Max(1, link.Height * pixelScale),
                Fill = Brushes.Transparent,
                Cursor = Cursors.Hand,
                IsHitTestVisible = true,
                Tag = link,
                ToolTip = link.ExternalUri ?? (link.DestinationPage.HasValue
                    ? $"Go to page {link.DestinationPage.Value}"
                    : "PDF link")
            };

            hitArea.PreviewMouseLeftButtonUp += LinkRegion_PreviewMouseLeftButtonUp;
            Canvas.SetLeft(hitArea, link.X * pixelScale);
            Canvas.SetTop(hitArea, link.Y * pixelScale);
            LinkOverlay.Children.Add(hitArea);
        }
    }

    private void LinkRegion_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PdfPageLink link })
        {
            Owner?.HandlePageLinkActivated(link);
            e.Handled = true;
        }
    }

    internal void ClearRenderedPage()
    {
        RenderedPage = null;
        PageImage.Source = null;
        AnnotationCanvas.Children.Clear();
        SelectionCanvas.Children.Clear();
        SearchHighlightCanvas.Children.Clear();
        LinkOverlay.Children.Clear();
    }

    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageAnnotationMouseDown(this, e);

    private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e) =>
        Owner?.HandlePageAnnotationMouseMove(this, e);

    private void AnnotationCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageAnnotationMouseUp(this, e);

    private void SelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageSelectionMouseDown(this, e);

    private void SelectionCanvas_MouseMove(object sender, MouseEventArgs e) =>
        Owner?.HandlePageSelectionMouseMove(this, e);

    private void SelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageSelectionMouseUp(this, e);
}
