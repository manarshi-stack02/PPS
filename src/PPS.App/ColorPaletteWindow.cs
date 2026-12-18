using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PPS.App;

/// <summary>
/// Offline colour chooser with preset swatches and editable #RRGGBB input.
/// </summary>
public sealed class ColorPaletteWindow : Window
{
    private readonly TextBox _hexInput;
    private readonly Border _preview;
    private readonly TextBlock _validation;
    private Color _selectedColor;

    private static readonly string[] Palette =
    [
        "#000000", "#404040", "#808080", "#BFBFBF", "#FFFFFF",
        "#7F1D1D", "#DC2626", "#F97316", "#F59E0B", "#FDE047",
        "#365314", "#16A34A", "#4ADE80", "#99F6E4", "#0F766E",
        "#155E75", "#0284C7", "#38BDF8", "#1D4ED8", "#6366F1",
        "#4C1D95", "#7E22CE", "#C026D3", "#DB2777", "#F472B6",
        "#92400E", "#B45309", "#D6D3D1", "#64748B", "#E2E8F0",
        "#FFF7CC", "#DCFCE7", "#FFEDD5", "#FCE7F3", "#DBEAFE"
    ];

    public Color SelectedColor => _selectedColor;

    public ColorPaletteWindow(Color initialColor)
    {
        _selectedColor = initialColor;

        Title = "Choose colour";
        Width = 390;
        Height = 360;
        MinWidth = 360;
        MinHeight = 330;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(248, 248, 250));
        FontFamily = new FontFamily("Segoe UI");

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "Choose a colour",
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(24, 24, 27)),
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(title);

        var previewRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
        previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

        _preview = new Border
        {
            Width = 42,
            Height = 32,
            CornerRadius = new CornerRadius(5),
            BorderBrush = new SolidColorBrush(Color.FromRgb(180, 180, 185)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(_selectedColor),
            VerticalAlignment = VerticalAlignment.Center
        };
        previewRow.Children.Add(_preview);

        _hexInput = new TextBox
        {
            Text = ToHex(_selectedColor),
            Height = 32,
            Padding = new Thickness(8, 5, 8, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        _hexInput.TextChanged += HexInput_TextChanged;
        Grid.SetColumn(_hexInput, 1);
        previewRow.Children.Add(_hexInput);

        var customHint = new TextBlock
        {
            Text = "#RRGGBB",
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 100, 108)),
            FontSize = 11
        };
        Grid.SetColumn(customHint, 2);
        previewRow.Children.Add(customHint);
        Grid.SetRow(previewRow, 1);
        root.Children.Add(previewRow);

        _validation = new TextBlock
        {
            Text = "Select a swatch or enter any hex colour.",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(90, 90, 98)),
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetRow(_validation, 2);
        root.Children.Add(_validation);

        var swatches = new UniformGrid
        {
            Columns = 7,
            Rows = 5,
            Margin = new Thickness(0, 0, 0, 12)
        };

        foreach (var value in Palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(value);
            var swatch = new Button
            {
                Margin = new Thickness(3),
                Padding = new Thickness(0),
                Width = 34,
                Height = 28,
                Background = new SolidColorBrush(color),
                BorderBrush = new SolidColorBrush(Color.FromRgb(185, 185, 190)),
                BorderThickness = new Thickness(1),
                ToolTip = value,
                Tag = value,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            swatch.Click += Swatch_Click;
            swatches.Children.Add(swatch);
        }

        Grid.SetRow(swatches, 3);
        root.Children.Add(swatches);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var cancel = new Button
        {
            Content = "Cancel",
            MinWidth = 82,
            Height = 34,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(12, 5, 12, 5)
        };
        cancel.Click += (_, _) => DialogResult = false;

        var apply = new Button
        {
            Content = "Use colour",
            MinWidth = 100,
            Height = 34,
            Padding = new Thickness(14, 5, 14, 5),
            Background = new SolidColorBrush(Color.FromRgb(229, 9, 32)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold
        };
        apply.Click += Apply_Click;

        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        Grid.SetRow(actions, 4);
        root.Children.Add(actions);

        Content = root;
    }

    private void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string hex)
            return;

        _hexInput.Text = hex;
    }

    private void HexInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_hexInput == null || _preview == null)
            return;

        var text = _hexInput.Text.Trim();
        if (TryParseHex(text, out var color))
        {
            _selectedColor = color;
            _preview.Background = new SolidColorBrush(color);
            _validation.Text = "Valid colour";
            _validation.Foreground = new SolidColorBrush(Color.FromRgb(22, 120, 70));
        }
        else
        {
            _validation.Text = "Enter a valid colour such as #E50920 or #2D8CFF.";
            _validation.Foreground = new SolidColorBrush(Color.FromRgb(190, 35, 45));
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseHex(_hexInput.Text.Trim(), out var color))
        {
            _validation.Text = "Enter a valid hex colour before applying.";
            return;
        }

        _selectedColor = color;
        DialogResult = true;
    }

    private static bool TryParseHex(string value, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var candidate = value.StartsWith('#') ? value : "#" + value;

        try
        {
            color = (Color)ColorConverter.ConvertFromString(candidate);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
