using Microsoft.Win32;
using PPS.App.Services;
using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PPS.App;

public partial class PdfProfessionalToolsWindow : Window
{
    private readonly PdfProfessionalToolsService _tools = new();

    public PdfProfessionalToolsWindow()
    {
        InitializeComponent();
        BuildToolTabs();
    }

    private void BuildToolTabs()
    {
        ToolsTabControl.Items.Add(CreateTab("Compression", BuildCompressionContent()));
        ToolsTabControl.Items.Add(CreateTab("Secure Redaction", BuildRedactionContent()));
        ToolsTabControl.Items.Add(CreateTab("Metadata", BuildMetadataContent()));
        ToolsTabControl.Items.Add(CreateTab("PDF Compare", BuildCompareContent()));
        ToolsTabControl.Items.Add(CreateTab("Batch Processing", BuildBatchContent()));
        ToolsTabControl.Items.Add(CreateTab("Legal Toolkit", BuildLegalContent()));
    }

    private static TabItem CreateTab(string header, UIElement content) =>
        new() { Header = header, Content = content, Padding = new Thickness(14, 8, 14, 8) };

    private static ScrollViewer WrapContent(StackPanel content) =>
        new()
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(4, 12, 8, 16)
        };

    private static StackPanel CreateContentStack() =>
        new() { Margin = new Thickness(8, 2, 8, 8), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left };

    private Border CreateSection(string title, string description)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush")
        });
        if (!string.IsNullOrWhiteSpace(description))
        {
            panel.Children.Add(new TextBlock
            {
                Text = description,
                Margin = new Thickness(0, 4, 0, 14),
                FontSize = 10.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            });
        }

        var border = new Border
        {
            Padding = new Thickness(18),
            Margin = new Thickness(0, 0, 0, 14),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = panel
        };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        border.Tag = panel;
        return border;
    }

    private static void AddToSection(Border section, UIElement child)
    {
        if (section.Tag is StackPanel panel)
            panel.Children.Add(child);
    }

    private TextBlock CreateLabel(string text) =>
        new()
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
            Foreground = (Brush)FindResource("TextPrimaryBrush")
        };

    private TextBox CreateTextBox(string text = "", bool multiLine = false, bool readOnly = false)
    {
        var box = new TextBox
        {
            Text = text,
            IsReadOnly = readOnly,
            AcceptsReturn = multiLine,
            TextWrapping = multiLine ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiLine ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Height = multiLine ? 92 : 34,
            Padding = new Thickness(9, 6, 9, 6),
            FontSize = 11,
            VerticalContentAlignment = multiLine ? VerticalAlignment.Top : VerticalAlignment.Center,
            BorderThickness = new Thickness(1)
        };
        box.SetResourceReference(TextBox.BackgroundProperty, "SurfaceAltBrush");
        box.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        box.SetResourceReference(TextBox.BorderBrushProperty, "BorderBrush");
        return box;
    }

    private Button CreateButton(string text, RoutedEventHandler handler, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(13, 7, 13, 7),
            MinHeight = 32,
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)FindResource(primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        button.Click += handler;
        return button;
    }

    private void AddField(Panel parent, string label, UIElement control)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        group.Children.Add(CreateLabel(label));
        group.Children.Add(control);
        parent.Children.Add(group);
    }

    private void AddPathField(
        Panel parent,
        string label,
        TextBox pathBox,
        RoutedEventHandler browseHandler,
        string buttonText = "Browse...")
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathBox.IsReadOnly = true;
        row.Children.Add(pathBox);
        var browse = CreateButton(buttonText, browseHandler);
        browse.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        AddField(parent, label, row);
    }

    private void AddComboField(Panel parent, string label, ComboBox combo)
    {
        combo.Height = 34;
        combo.MinWidth = 170;
        combo.FontSize = 11;
        combo.VerticalContentAlignment = VerticalAlignment.Center;
        combo.SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
        combo.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        combo.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        AddField(parent, label, combo);
    }

    private static ComboBox CreateCombo(params (string Label, int Value)[] options)
    {
        var combo = new ComboBox();
        foreach (var option in options)
            combo.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Value });
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
        return combo;
    }

    private static int SelectedInt(ComboBox combo, int fallback)
    {
        if (combo.SelectedItem is ComboBoxItem item &&
            int.TryParse(Convert.ToString(item.Tag, CultureInfo.InvariantCulture), out var value))
            return value;
        return fallback;
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = Math.Max(0, bytes);
        var index = 0;
        while (size >= 1024 && index < units.Length - 1)
        {
            size /= 1024;
            index++;
        }
        return size.ToString("0.##", CultureInfo.InvariantCulture) + " " + units[index];
    }

    private string? BrowseForPdf(string title, bool multiselect = false)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "PDF documents (*.pdf)|*.pdf",
            CheckFileExists = true,
            Multiselect = multiselect
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? BrowseForOutput(string sourcePath, string suffix)
    {
        var suggested = Path.GetFileNameWithoutExtension(sourcePath) + suffix + ".pdf";
        var dialog = new SaveFileDialog
        {
            Title = "Save PDF copy",
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = suggested,
            InitialDirectory = Path.GetDirectoryName(sourcePath)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
