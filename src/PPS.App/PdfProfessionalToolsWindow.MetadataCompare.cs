using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PPS.App;

public partial class PdfProfessionalToolsWindow
{
    private TextBox _metadataSource = null!;
    private TextBox _metadataOutput = null!;
    private TextBox _metadataTitle = null!;
    private TextBox _metadataAuthor = null!;
    private TextBox _metadataSubject = null!;
    private TextBox _metadataKeywords = null!;
    private TextBox _metadataCreator = null!;
    private TextBox _metadataProducer = null!;
    private Button _metadataSave = null!;
    private TextBlock _metadataStatus = null!;

    private TextBox _compareLeftPath = null!;
    private TextBox _compareRightPath = null!;
    private TextBlock _compareSummary = null!;
    private ListBox _comparePagesList = null!;
    private TextBox _compareLeftText = null!;
    private TextBox _compareRightText = null!;
    private System.Collections.Generic.IReadOnlyList<PPS.App.Services.PdfPageTextComparison> _comparisonPages = [];

    private UIElement BuildMetadataContent()
    {
        var root = CreateContentStack();
        var section = CreateSection(
            "PDF document properties",
            "Read and update standard PDF Info metadata. Producer is displayed read-only because PDFsharp manages it. The source document is never overwritten.");
        _metadataSource = CreateTextBox(readOnly: true);
        _metadataOutput = CreateTextBox(readOnly: true);
        AddPathField((Panel)section.Tag, "Source PDF", _metadataSource, BrowseMetadataSource_Click);
        AddPathField((Panel)section.Tag, "Save updated copy", _metadataOutput, BrowseMetadataOutput_Click);

        _metadataTitle = CreateTextBox();
        _metadataAuthor = CreateTextBox();
        _metadataSubject = CreateTextBox();
        _metadataKeywords = CreateTextBox();
        _metadataCreator = CreateTextBox();
        _metadataProducer = CreateTextBox(readOnly: true);
        AddField((Panel)section.Tag, "Title", _metadataTitle);
        AddField((Panel)section.Tag, "Author", _metadataAuthor);
        AddField((Panel)section.Tag, "Subject", _metadataSubject);
        AddField((Panel)section.Tag, "Keywords", _metadataKeywords);
        AddField((Panel)section.Tag, "Creator", _metadataCreator);
        AddField((Panel)section.Tag, "Producer · read-only", _metadataProducer);

        _metadataSave = CreateButton("Save Metadata to New PDF", SaveMetadata_Click, primary: true);
        AddToSection(section, _metadataSave);
        _metadataStatus = CreateStatusText("Choose a PDF to load its current metadata.");
        AddToSection(section, _metadataStatus);
        root.Children.Add(section);
        return WrapContent(root);
    }

    private UIElement BuildCompareContent()
    {
        var root = CreateContentStack();
        var section = CreateSection(
            "Compare two PDF documents",
            "Compares selectable text page by page. Scanned pages without searchable text are not OCR-compared. Use the page list to inspect the extracted text side by side.");
        _compareLeftPath = CreateTextBox(readOnly: true);
        _compareRightPath = CreateTextBox(readOnly: true);
        AddPathField((Panel)section.Tag, "Original / Version A", _compareLeftPath, BrowseCompareLeft_Click);
        AddPathField((Panel)section.Tag, "Revised / Version B", _compareRightPath, BrowseCompareRight_Click);

        var compareButton = CreateButton("Compare Documents", Compare_Click, primary: true);
        AddToSection(section, compareButton);
        _compareSummary = CreateStatusText("Select two PDFs to begin.");
        AddToSection(section, _compareSummary);
        root.Children.Add(section);

        var results = CreateSection("Changed pages", "Pages with different extracted text or a page missing from one document.");
        _comparePagesList = new ListBox
        {
            Height = 150,
            DisplayMemberPath = nameof(PPS.App.Services.PdfPageTextComparison.PageLabel),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 4, 0, 8)
        };
        _comparePagesList.SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
        _comparePagesList.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        _comparePagesList.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        _comparePagesList.SelectionChanged += ComparePagesList_SelectionChanged;
        AddToSection(results, _comparePagesList);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var leftPanel = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
        var rightPanel = new StackPanel { Margin = new Thickness(7, 0, 0, 0) };
        leftPanel.Children.Add(CreateLabel("VERSION A"));
        rightPanel.Children.Add(CreateLabel("VERSION B"));
        _compareLeftText = CreateTextBox(multiLine: true, readOnly: true);
        _compareRightText = CreateTextBox(multiLine: true, readOnly: true);
        _compareLeftText.Height = 260;
        _compareRightText.Height = 260;
        leftPanel.Children.Add(_compareLeftText);
        rightPanel.Children.Add(_compareRightText);
        Grid.SetColumn(leftPanel, 0);
        Grid.SetColumn(rightPanel, 1);
        split.Children.Add(leftPanel);
        split.Children.Add(rightPanel);
        AddToSection(results, split);
        root.Children.Add(results);
        return WrapContent(root);
    }

    private void BrowseMetadataSource_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseForPdf("Select a PDF to inspect metadata");
        if (path is null)
            return;

        _metadataSource.Text = path;
        _metadataOutput.Text = string.Empty;
        try
        {
            var metadata = _tools.ReadMetadata(path);
            _metadataTitle.Text = metadata.Title;
            _metadataAuthor.Text = metadata.Author;
            _metadataSubject.Text = metadata.Subject;
            _metadataKeywords.Text = metadata.Keywords;
            _metadataCreator.Text = metadata.Creator;
            _metadataProducer.Text = metadata.Producer;
            _metadataStatus.Text = "Metadata loaded. Edit the fields and save a separate copy.";
        }
        catch (Exception ex)
        {
            _metadataStatus.Text = "Could not read metadata: " + ex.Message;
        }
    }

    private void BrowseMetadataOutput_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_metadataSource.Text))
        {
            _metadataStatus.Text = "Choose a source PDF first.";
            return;
        }
        _metadataOutput.Text = BrowseForOutput(_metadataSource.Text, "_metadata") ?? _metadataOutput.Text;
    }

    private async void SaveMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_metadataSource.Text))
        {
            _metadataStatus.Text = "Choose an existing source PDF.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_metadataOutput.Text))
        {
            BrowseMetadataOutput_Click(sender, e);
            if (string.IsNullOrWhiteSpace(_metadataOutput.Text))
                return;
        }

        _metadataSave.IsEnabled = false;
        _metadataStatus.Text = "Writing metadata to a new PDF copy…";
        try
        {
            var metadata = new PPS.App.Services.PdfDocumentMetadata(
                _metadataTitle.Text,
                _metadataAuthor.Text,
                _metadataSubject.Text,
                _metadataKeywords.Text,
                _metadataCreator.Text,
                _metadataProducer.Text);
            await Task.Run(() => _tools.SaveMetadataCopy(_metadataSource.Text, _metadataOutput.Text, metadata));
            _metadataStatus.Text = "Metadata saved successfully · Original PDF unchanged.";
        }
        catch (Exception ex)
        {
            _metadataStatus.Text = "Metadata update failed: " + ex.Message;
        }
        finally
        {
            _metadataSave.IsEnabled = true;
        }
    }

    private void BrowseCompareLeft_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseForPdf("Select the first PDF to compare");
        if (path is not null)
            _compareLeftPath.Text = path;
    }

    private void BrowseCompareRight_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseForPdf("Select the second PDF to compare");
        if (path is not null)
            _compareRightPath.Text = path;
    }

    private async void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_compareLeftPath.Text) || !File.Exists(_compareRightPath.Text))
        {
            _compareSummary.Text = "Choose two existing PDF documents.";
            return;
        }

        _compareSummary.Text = "Extracting and comparing text locally…";
        _comparePagesList.ItemsSource = null;
        _comparisonPages = [];
        _compareLeftText.Clear();
        _compareRightText.Clear();

        try
        {
            var result = await Task.Run(() => _tools.CompareText(
                _compareLeftPath.Text, _compareRightPath.Text, CancellationToken.None));
            _comparisonPages = result.ChangedPages;
            _comparePagesList.ItemsSource = _comparisonPages;
            _compareSummary.Text = "Comparison complete · Version A: " + result.LeftPageCount +
                " page(s) · Version B: " + result.RightPageCount +
                " page(s) · " + result.ChangedPages.Count + " changed page(s).";
            if (_comparisonPages.Count > 0)
                _comparePagesList.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            _compareSummary.Text = "Comparison failed: " + ex.Message;
        }
    }

    private void ComparePagesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_comparePagesList.SelectedItem is not PPS.App.Services.PdfPageTextComparison item)
            return;
        _compareLeftText.Text = item.LeftText;
        _compareRightText.Text = item.RightText;
    }
}
