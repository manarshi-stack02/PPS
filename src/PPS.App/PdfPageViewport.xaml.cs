using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Linq;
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
    internal Canvas FormOverlay => FormFieldOverlay;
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

        // Raster pixels can exceed the WPF layout size on high-DPI monitors.
        // Keep annotations, forms, links and scrolling in device-independent pixels.
        PageImage.Width = page.LayoutWidthDip;
        PageImage.Height = page.LayoutHeightDip;
        AnnotationCanvas.Width = page.LayoutWidthDip;
        AnnotationCanvas.Height = page.LayoutHeightDip;
        SelectionCanvas.Width = page.LayoutWidthDip;
        SelectionCanvas.Height = page.LayoutHeightDip;
        SearchHighlightCanvas.Width = page.LayoutWidthDip;
        SearchHighlightCanvas.Height = page.LayoutHeightDip;
        LinkOverlay.Width = page.LayoutWidthDip;
        LinkOverlay.Height = page.LayoutHeightDip;
        FormFieldOverlay.Width = page.LayoutWidthDip;
        FormFieldOverlay.Height = page.LayoutHeightDip;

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

    internal void SetFormFields(
        IReadOnlyList<PdfFormField> fields,
        double zoom,
        IReadOnlyDictionary<string, string> values,
        Action<PdfFormField, string> onChanged)
    {
        FormFieldOverlay.Children.Clear();
        var pixelScale = (96.0 * zoom) / 72.0;

        foreach (var field in fields)
        {
            var value = values.TryGetValue(field.Name, out var currentValue)
                ? currentValue
                : field.Value;
            Control? control = field.Kind switch
            {
                PdfFormFieldKind.TextBox => CreateTextControl(field, value, onChanged),
                PdfFormFieldKind.CheckBox => CreateCheckControl(field, value, onChanged),
                PdfFormFieldKind.RadioButton => CreateRadioControl(field, value, onChanged),
                PdfFormFieldKind.ComboBox => CreateComboControl(field, value, onChanged),
                _ => null
            };

            if (control is null)
                continue;

            control.Width = Math.Max(18, field.Width * pixelScale);
            control.Height = Math.Max(18, field.Height * pixelScale);
            control.IsEnabled = !field.IsReadOnly;
            control.ToolTip = field.IsRequired
                ? $"{field.Name} · Required"
                : field.Name;
            control.Margin = new Thickness(0);
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
            control.VerticalAlignment = VerticalAlignment.Stretch;
            control.SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
            control.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            control.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
            Canvas.SetLeft(control, field.X * pixelScale);
            Canvas.SetTop(control, field.Y * pixelScale);
            FormFieldOverlay.Children.Add(control);
        }
    }

    internal void RefreshFormValues(IReadOnlyDictionary<string, string> values)
    {
        foreach (var control in FormFieldOverlay.Children.OfType<Control>())
        {
            if (control.Tag is not PdfFormField field || !values.TryGetValue(field.Name, out var value))
                continue;

            switch (control)
            {
                case RadioButton radio:
                    radio.IsChecked = string.Equals(field.ExportValue, value, StringComparison.Ordinal);
                    break;
                case CheckBox check:
                    check.IsChecked = !string.Equals(value, "Off", StringComparison.OrdinalIgnoreCase) &&
                                      !string.IsNullOrWhiteSpace(value);
                    break;
                case ComboBox combo:
                    combo.SelectedItem = combo.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(item => string.Equals(item.Tag as string, value, StringComparison.Ordinal));
                    break;
            }
        }
    }

    private static TextBox CreateTextControl(
        PdfFormField field,
        string value,
        Action<PdfFormField, string> onChanged)
    {
        var control = new TextBox
        {
            Tag = field,
            Text = value,
            FontSize = 10,
            Padding = new Thickness(3, 1, 3, 1),
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            AcceptsReturn = false
        };
        if (!field.IsReadOnly)
            control.TextChanged += (_, _) => onChanged(field, control.Text);
        return control;
    }

    private static CheckBox CreateCheckControl(
        PdfFormField field,
        string value,
        Action<PdfFormField, string> onChanged)
    {
        var control = new CheckBox
        {
            Tag = field,
            IsThreeState = false,
            IsChecked = !string.Equals(value, "Off", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(value),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(1)
        };
        if (!field.IsReadOnly)
        {
            control.Checked += (_, _) => onChanged(field, field.ExportValue);
            control.Unchecked += (_, _) => onChanged(field, "Off");
        }
        return control;
    }

    private static RadioButton CreateRadioControl(
        PdfFormField field,
        string value,
        Action<PdfFormField, string> onChanged)
    {
        var control = new RadioButton
        {
            Tag = field,
            GroupName = field.Name,
            IsChecked = string.Equals(field.ExportValue, value, StringComparison.Ordinal),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(1)
        };
        if (!field.IsReadOnly)
            control.Checked += (_, _) => onChanged(field, field.ExportValue);
        return control;
    }

    private static ComboBox CreateComboControl(
        PdfFormField field,
        string value,
        Action<PdfFormField, string> onChanged)
    {
        var control = new ComboBox
        {
            Tag = field,
            FontSize = 10,
            Padding = new Thickness(3, 0, 3, 0),
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        foreach (var option in field.Options)
            control.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Value });

        control.SelectedItem = control.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, value, StringComparison.Ordinal));
        if (!field.IsReadOnly)
        {
            control.SelectionChanged += (_, _) =>
            {
                if (control.SelectedItem is ComboBoxItem selected && selected.Tag is string selectedValue)
                    onChanged(field, selectedValue);
            };
        }
        return control;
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
        FormFieldOverlay.Children.Clear();
    }

    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageAnnotationMouseDown(this, e);

    private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e) =>
        Owner?.HandlePageAnnotationMouseMove(this, e);

    private void AnnotationCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageAnnotationMouseUp(this, e);

    private void SelectionCanvas_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Owner?.HandlePageSelectionRightClick(this, e);
        if (SelectionCanvas.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault() is MenuItem deleteItem)
            deleteItem.IsEnabled = Owner?.HasSelectedMarkupOnPage(PageNumber) == true;
    }

    private void DeleteMarkupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Owner?.DeleteSelectedMarkup();
        e.Handled = true;
    }

    private void SelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageSelectionMouseDown(this, e);

    private void SelectionCanvas_MouseMove(object sender, MouseEventArgs e) =>
        Owner?.HandlePageSelectionMouseMove(this, e);

    private void SelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        Owner?.HandlePageSelectionMouseUp(this, e);
}
