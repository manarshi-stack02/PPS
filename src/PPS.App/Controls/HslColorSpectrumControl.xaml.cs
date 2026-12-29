using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace PPS.App.Controls;

/// <summary>Reusable HSL selector. Its spectrum bitmap is cached until size or DPI changes.</summary>
public partial class HslColorSpectrumControl : UserControl
{
    private static readonly System.Collections.Generic.IReadOnlyList<Color> DefaultPresetColors =
        Array.AsReadOnly(new[]
        {
            Color.FromRgb(209, 37, 52), Color.FromRgb(242, 92, 67),
            Color.FromRgb(245, 158, 11), Color.FromRgb(34, 197, 94),
            Color.FromRgb(59, 130, 246), Color.FromRgb(168, 85, 247)
        });

    private WriteableBitmap? _spectrumBitmap;
    private int _cachedPixelWidth, _cachedPixelHeight;
    private double _cachedDpiScaleX, _cachedDpiScaleY;
    private bool _isPointerDragging, _isSynchronizingHexText;

    public HslColorSpectrumControl()
    {
        InitializeComponent();
        UpdateEyedropperVisibility();
        UpdateSelectedColourVisuals();
        UpdateRecentColoursVisibility();
    }

    public static readonly DependencyProperty SelectedColorProperty =
        DependencyProperty.Register(
            nameof(SelectedColor), typeof(Color), typeof(HslColorSpectrumControl),
            new FrameworkPropertyMetadata(Color.FromRgb(209, 37, 52),
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedColorPropertyChanged));

    public Color SelectedColor
    {
        get => (Color)GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    public static readonly DependencyProperty ShowEyedropperProperty =
        DependencyProperty.Register(nameof(ShowEyedropper), typeof(bool),
            typeof(HslColorSpectrumControl), new PropertyMetadata(true, OnShowEyedropperChanged));

    public bool ShowEyedropper
    {
        get => (bool)GetValue(ShowEyedropperProperty);
        set => SetValue(ShowEyedropperProperty, value);
    }

    public static readonly DependencyProperty EyedropperCommandProperty =
        DependencyProperty.Register(nameof(EyedropperCommand), typeof(ICommand),
            typeof(HslColorSpectrumControl), new PropertyMetadata(null));

    public ICommand? EyedropperCommand
    {
        get => (ICommand?)GetValue(EyedropperCommandProperty);
        set => SetValue(EyedropperCommandProperty, value);
    }

    public static readonly DependencyProperty PresetColorsProperty =
        DependencyProperty.Register(nameof(PresetColors),
            typeof(System.Collections.Generic.IEnumerable<Color>),
            typeof(HslColorSpectrumControl), new PropertyMetadata(DefaultPresetColors));

    public System.Collections.Generic.IEnumerable<Color>? PresetColors
    {
        get => (System.Collections.Generic.IEnumerable<Color>?)GetValue(PresetColorsProperty);
        set => SetValue(PresetColorsProperty, value);
    }

    /// <summary>Most recently selected colours, newest first, capped at six.</summary>
    public ObservableCollection<Color> RecentColors { get; } = new();

    public static readonly RoutedEvent PickFromPageRequestedEvent =
        EventManager.RegisterRoutedEvent(nameof(PickFromPageRequested), RoutingStrategy.Bubble,
            typeof(RoutedEventHandler), typeof(HslColorSpectrumControl));

    public event RoutedEventHandler PickFromPageRequested
    {
        add => AddHandler(PickFromPageRequestedEvent, value);
        remove => RemoveHandler(PickFromPageRequestedEvent, value);
    }

    public event EventHandler<SelectedColorChangedEventArgs>? SelectedColorChanged;

    private static void OnSelectedColorPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not HslColorSpectrumControl control) return;
        var oldColor = (Color)e.OldValue;
        var newColor = (Color)e.NewValue;

        control.UpdateSelectedColourVisuals();
        if (!control._isPointerDragging) control.AddRecentColour(newColor);

        control.SelectedColorChanged?.Invoke(control, new SelectedColorChangedEventArgs(oldColor, newColor));
    }

    private static void OnShowEyedropperChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HslColorSpectrumControl control) control.UpdateEyedropperVisibility();
    }

    private void Control_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateSpectrumBitmap();
        UpdateSelectedColourVisuals();
        UpdateRecentColoursVisibility();
        UpdateEyedropperVisibility();
    }

    private void SpectrumSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSpectrumBitmap();
        UpdateReticlePosition();
    }

    private void UpdateSpectrumBitmap()
    {
        if (!IsLoaded || SpectrumInputSurface.ActualWidth <= 1 || SpectrumInputSurface.ActualHeight <= 1)
            return;

        var dpi = VisualTreeHelper.GetDpi(SpectrumInputSurface);
        var width = Math.Max(2, (int)Math.Ceiling(SpectrumInputSurface.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(2, (int)Math.Ceiling(SpectrumInputSurface.ActualHeight * dpi.DpiScaleY));

        if (_spectrumBitmap is not null && width == _cachedPixelWidth && height == _cachedPixelHeight &&
            Math.Abs(dpi.DpiScaleX - _cachedDpiScaleX) < 0.001 &&
            Math.Abs(dpi.DpiScaleY - _cachedDpiScaleY) < 0.001)
            return;

        var bitmap = new WriteableBitmap(width, height,
            96d * dpi.DpiScaleX, 96d * dpi.DpiScaleY, PixelFormats.Bgra32, null);
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        var xDenominator = Math.Max(1, width - 1);
        var yDenominator = Math.Max(1, height - 1);

        // The static HSL plane is never regenerated during pointer movement.
        for (var y = 0; y < height; y++)
        {
            var lightness = 1d - (double)y / yDenominator;
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                var hue = (double)x / xDenominator * 360d;
                var color = HslColorMath.HslToRgb(hue, 1d, lightness);
                var offset = row + x * 4;
                pixels[offset] = color.B;
                pixels[offset + 1] = color.G;
                pixels[offset + 2] = color.R;
                pixels[offset + 3] = 255;
            }
        }

        bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, stride, 0);
        _spectrumBitmap = bitmap;
        _cachedPixelWidth = width;
        _cachedPixelHeight = height;
        _cachedDpiScaleX = dpi.DpiScaleX;
        _cachedDpiScaleY = dpi.DpiScaleY;
        SpectrumImage.Source = bitmap;
    }

    private void SpectrumSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _isPointerDragging = SpectrumInputSurface.CaptureMouse();
        if (!_isPointerDragging) return;
        UpdateColourFromPointer(e.GetPosition(SpectrumInputSurface));
        e.Handled = true;
    }

    private void SpectrumSurface_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPointerDragging || e.LeftButton != MouseButtonState.Pressed) return;
        UpdateColourFromPointer(e.GetPosition(SpectrumInputSurface));
        e.Handled = true;
    }

    private void SpectrumSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPointerDragging) return;
        UpdateColourFromPointer(e.GetPosition(SpectrumInputSurface));
        _isPointerDragging = false;
        SpectrumInputSurface.ReleaseMouseCapture();
        AddRecentColour(SelectedColor);
        e.Handled = true;
    }

    private void SpectrumSurface_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isPointerDragging) return;
        _isPointerDragging = false;
        AddRecentColour(SelectedColor);
    }

    private void UpdateColourFromPointer(Point point)
    {
        var width = Math.Max(1d, SpectrumInputSurface.ActualWidth - 1d);
        var height = Math.Max(1d, SpectrumInputSurface.ActualHeight - 1d);
        var x = Math.Clamp(point.X, 0d, width);
        var y = Math.Clamp(point.Y, 0d, height);
        SelectedColor = HslColorMath.HslToRgb(x / width * 360d, 1d, 1d - y / height);
    }

    private void UpdateSelectedColourVisuals()
    {
        if (HexTextBox is null) return;
        _isSynchronizingHexText = true;
        try { HexTextBox.Text = $"#{SelectedColor.R:X2}{SelectedColor.G:X2}{SelectedColor.B:X2}"; }
        finally { _isSynchronizingHexText = false; }

        var brush = new SolidColorBrush(SelectedColor);
        brush.Freeze();
        PreviewDot.Fill = brush;

        var reticleBrush = new SolidColorBrush(SelectedColor);
        reticleBrush.Freeze();
        ReticleInnerDot.Fill = reticleBrush;
        UpdateReticlePosition();
    }

    private void UpdateReticlePosition()
    {
        if (ReticleCanvas is null || ReticleOuterRing is null || ReticleInnerDot is null) return;
        var width = ReticleCanvas.ActualWidth;
        var height = ReticleCanvas.ActualHeight;
        if (width <= 0 || height <= 0) return;

        var hsl = HslColorMath.RgbToHsl(SelectedColor);
        var x = hsl.Hue / 360d * Math.Max(0d, width - 1d);
        var y = (1d - hsl.Lightness) * Math.Max(0d, height - 1d);
        var radius = ReticleOuterRing.Width / 2d;
        x = Math.Clamp(x, radius, Math.Max(radius, width - radius));
        y = Math.Clamp(y, radius, Math.Max(radius, height - radius));

        Canvas.SetLeft(ReticleOuterRing, x - radius);
        Canvas.SetTop(ReticleOuterRing, y - radius);
        Canvas.SetLeft(ReticleInnerDot, x - ReticleInnerDot.Width / 2d);
        Canvas.SetTop(ReticleInnerDot, y - ReticleInnerDot.Height / 2d);
    }

    private void HexTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSynchronizingHexText || HexTextBox.Text.Length != 7) return;
        var value = HexTextBox.Text.Trim();
        if (value.Length != 7 || value[0] != '#' ||
            !byte.TryParse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
            !byte.TryParse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
            !byte.TryParse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return;
        SelectedColor = Color.FromRgb(r, g, b);
    }

    private void HexTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        HexTextBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        e.Handled = true;
    }

    private void SwatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Color color }) SelectedColor = color;
        e.Handled = true;
    }

    private void EyedropperButton_Click(object sender, RoutedEventArgs e)
    {
        RaiseEvent(new RoutedEventArgs(PickFromPageRequestedEvent, this));
    }

    private void UpdateEyedropperVisibility()
    {
        if (EyedropperButton is not null)
            EyedropperButton.Visibility = ShowEyedropper ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddRecentColour(Color color)
    {
        if (RecentColors.Contains(color)) RecentColors.Remove(color);
        RecentColors.Insert(0, color);
        while (RecentColors.Count > 6) RecentColors.RemoveAt(RecentColors.Count - 1);
        UpdateRecentColoursVisibility();
    }

    private void UpdateRecentColoursVisibility()
    {
        if (RecentColorsPanel is not null)
            RecentColorsPanel.Visibility = RecentColors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}

public sealed class SelectedColorChangedEventArgs : EventArgs
{
    public SelectedColorChangedEventArgs(Color oldColor, Color newColor)
    {
        OldColor = oldColor;
        NewColor = newColor;
    }
    public Color OldColor { get; }
    public Color NewColor { get; }
}

public sealed class ColorToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Color color) return Brushes.Transparent;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class SwatchBorderBrushConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var selected = values.Length >= 2 && values[0] is Color swatch &&
                       values[1] is Color current && swatch == current;
        if (selected) return new SolidColorBrush(Color.FromRgb(209, 37, 52));
        return Brushes.Transparent;
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();
}

public sealed class SwatchBorderThicknessConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var selected = values.Length >= 2 && values[0] is Color swatch &&
                       values[1] is Color current && swatch == current;
        return selected ? new Thickness(2) : new Thickness(1);
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();
}

public sealed class SwatchGlowEffectConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var selected = values.Length >= 2 && values[0] is Color swatch &&
                       values[1] is Color current && swatch == current;
        if (!selected) return null!;
        var effect = new DropShadowEffect
        {
            Color = Color.FromRgb(209, 37, 52), BlurRadius = 7, ShadowDepth = 0, Opacity = 0.42
        };
        effect.Freeze();
        return effect;
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();
}
