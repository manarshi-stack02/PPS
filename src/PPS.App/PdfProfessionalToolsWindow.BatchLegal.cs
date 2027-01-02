using Microsoft.Win32;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using PPS.App.Services;

namespace PPS.App;

public partial class PdfProfessionalToolsWindow
{
    private readonly ObservableCollection<string> _batchFiles = [];
    private readonly ObservableCollection<string> _batchLog = [];
    private TextBox _batchFolder = null!;
    private ComboBox _batchOperation = null!;
    private ComboBox _batchDpi = null!;
    private ComboBox _batchQuality = null!;
    private StackPanel _batchCompressionOptions = null!;
    private StackPanel _batchBatesOptions = null!;
    private TextBox _batchPrefix = null!;
    private TextBox _batchStart = null!;
    private TextBox _batchMatter = null!;
    private ListBox _batchList = null!;
    private ListBox _batchResults = null!;
    private ProgressBar _batchProgress = null!;
    private TextBlock _batchStatus = null!;
    private Button _batchRun = null!;

    private TextBox _legalSource = null!;
    private TextBox _legalOutput = null!;
    private TextBox _legalMatter = null!;
    private TextBox _legalPrefix = null!;
    private TextBox _legalStart = null!;
    private TextBox _legalDigits = null!;
    private TextBox _legalFooter = null!;
    private Button _legalRun = null!;
    private TextBlock _legalStatus = null!;

    private UIElement BuildBatchContent()
    {
        var root = CreateContentStack();
        var section = CreateSection(
            "Batch PDF queue",
            "Process multiple documents one by one on this PC. Failed files are logged and do not stop the remaining queue.");
        _batchList = new ListBox
        {
            Height = 150,
            ItemsSource = _batchFiles,
            Margin = new Thickness(0, 4, 0, 8),
            BorderThickness = new Thickness(1)
        };
        _batchList.SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
        _batchList.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        _batchList.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        AddToSection(section, _batchList);

        var fileActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        fileActions.Children.Add(CreateButton("Add PDFs...", BatchAddFiles_Click));
        fileActions.Children.Add(CreateButton("Remove Selected", BatchRemoveSelected_Click));
        fileActions.Children.Add(CreateButton("Clear Queue", BatchClear_Click));
        AddToSection(section, fileActions);

        _batchFolder = CreateTextBox(readOnly: true);
        AddPathField((Panel)section.Tag, "Output folder", _batchFolder, BatchChooseFolder_Click, "Choose Folder...");
        _batchOperation = new ComboBox { Height = 34, FontSize = 11, VerticalContentAlignment = VerticalAlignment.Center };
        _batchOperation.Items.Add(new ComboBoxItem { Content = "Compress PDFs", Tag = "compress" });
        _batchOperation.Items.Add(new ComboBoxItem { Content = "Apply Bates numbering", Tag = "bates" });
        _batchOperation.SelectedIndex = 0;
        _batchOperation.SelectionChanged += BatchOperation_SelectionChanged;
        AddComboField((Panel)section.Tag, "Batch operation", _batchOperation);

        _batchCompressionOptions = new StackPanel();
        _batchDpi = CreateCombo(("96 DPI", 96), ("120 DPI", 120), ("150 DPI", 150), ("200 DPI", 200), ("300 DPI", 300));
        _batchDpi.SelectedIndex = 2;
        _batchQuality = CreateCombo(("70", 70), ("82 · balanced", 82), ("90", 90), ("95", 95));
        _batchQuality.SelectedIndex = 1;
        AddComboField(_batchCompressionOptions, "Compression resolution", _batchDpi);
        AddComboField(_batchCompressionOptions, "JPEG quality", _batchQuality);
        _batchCompressionOptions.Children.Add(CreateNotice(
            "Batch compression rasterizes each page and flattens text, vectors, forms, annotations and signatures. Keep the originals."));
        AddToSection(section, _batchCompressionOptions);

        _batchBatesOptions = new StackPanel();
        _batchPrefix = CreateTextBox("PPS-");
        _batchStart = CreateTextBox("1");
        _batchMatter = CreateTextBox();
        AddField(_batchBatesOptions, "Bates prefix", _batchPrefix);
        AddField(_batchBatesOptions, "Starting number", _batchStart);
        AddField(_batchBatesOptions, "Case / matter label", _batchMatter);
        _batchBatesOptions.Visibility = Visibility.Collapsed;
        AddToSection(section, _batchBatesOptions);

        _batchProgress = new ProgressBar { Height = 7, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 10, 0, 8) };
        AddToSection(section, _batchProgress);
        _batchRun = CreateButton("Run Batch", BatchRun_Click, primary: true);
        AddToSection(section, _batchRun);
        _batchStatus = CreateStatusText("Add PDFs to the queue and choose an output folder.");
        AddToSection(section, _batchStatus);
        root.Children.Add(section);

        var results = CreateSection("Batch results", "Each file reports success or its own error. Original files are never overwritten.");
        _batchResults = new ListBox { Height = 160, ItemsSource = _batchLog, BorderThickness = new Thickness(1) };
        _batchResults.SetResourceReference(Control.BackgroundProperty, "SurfaceAltBrush");
        _batchResults.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        _batchResults.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        AddToSection(results, _batchResults);
        root.Children.Add(results);
        return WrapContent(root);
    }

    private UIElement BuildLegalContent()
    {
        var root = CreateContentStack();
        var section = CreateSection(
            "Legal document preparation · Bates numbering",
            "Apply sequential Bates identifiers and optional case/matter footer text to every page. Existing selectable text and vector content are preserved.");
        _legalSource = CreateTextBox(readOnly: true);
        _legalOutput = CreateTextBox(readOnly: true);
        _legalMatter = CreateTextBox();
        _legalPrefix = CreateTextBox("CASE-");
        _legalStart = CreateTextBox("1");
        _legalDigits = CreateTextBox("6");
        _legalFooter = CreateTextBox();
        AddPathField((Panel)section.Tag, "Source PDF", _legalSource, BrowseLegalSource_Click);
        AddPathField((Panel)section.Tag, "Save stamped copy", _legalOutput, BrowseLegalOutput_Click);
        AddField((Panel)section.Tag, "Case / matter name", _legalMatter);
        AddField((Panel)section.Tag, "Bates prefix", _legalPrefix);
        AddField((Panel)section.Tag, "Starting number", _legalStart);
        AddField((Panel)section.Tag, "Number of digits", _legalDigits);
        AddField((Panel)section.Tag, "Exhibit / document label (optional)", _legalFooter);
        AddToSection(section, CreateNotice(
            "Example: prefix CASE- with six digits produces CASE-000001, CASE-000002, and so on. Stamping creates a new PDF. Any prior digital signature will be invalidated in the stamped copy; preserve the signed original."));
        _legalRun = CreateButton("Apply Bates Numbering", ApplyLegalBates_Click, primary: true);
        AddToSection(section, _legalRun);
        _legalStatus = CreateStatusText("Choose a PDF to prepare.");
        AddToSection(section, _legalStatus);
        root.Children.Add(section);
        return WrapContent(root);
    }

    private void BatchOperation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var mode = (_batchOperation.SelectedItem as ComboBoxItem)?.Tag as string;
        _batchCompressionOptions.Visibility = mode == "compress" ? Visibility.Visible : Visibility.Collapsed;
        _batchBatesOptions.Visibility = mode == "bates" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BatchAddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add PDFs to batch queue",
            Filter = "PDF documents (*.pdf)|*.pdf",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        foreach (var path in dialog.FileNames)
        {
            if (!_batchFiles.Any(existing => string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)))
                _batchFiles.Add(path);
        }
        _batchStatus.Text = _batchFiles.Count + " PDF file(s) in the batch queue.";
    }

    private void BatchRemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_batchList.SelectedItem is string selected)
            _batchFiles.Remove(selected);
        _batchStatus.Text = _batchFiles.Count + " PDF file(s) remain in the queue.";
    }

    private void BatchClear_Click(object sender, RoutedEventArgs e)
    {
        _batchFiles.Clear();
        _batchLog.Clear();
        _batchStatus.Text = "Batch queue cleared.";
        _batchProgress.Value = 0;
    }

    private void BatchChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose batch output folder",
            Multiselect = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) == true)
            _batchFolder.Text = dialog.FolderName;
    }

    private async void BatchRun_Click(object sender, RoutedEventArgs e)
    {
        if (_batchFiles.Count == 0)
        {
            _batchStatus.Text = "Add at least one PDF to the queue.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_batchFolder.Text))
        {
            BatchChooseFolder_Click(sender, e);
            if (string.IsNullOrWhiteSpace(_batchFolder.Text))
                return;
        }

        var folder = _batchFolder.Text;
        Directory.CreateDirectory(folder);
        var mode = (_batchOperation.SelectedItem as ComboBoxItem)?.Tag as string ?? "compress";
        long nextBatesNumber = 1;
        if (mode == "bates" &&
            !long.TryParse(_batchStart.Text, out nextBatesNumber))
        {
            _batchStatus.Text = "Enter a valid starting Bates number.";
            return;
        }

        _batchRun.IsEnabled = false;
        _batchLog.Clear();
        _batchProgress.Value = 0;
        var files = _batchFiles.ToArray();

        try
        {
            for (var index = 0; index < files.Length; index++)
            {
                var source = files[index];
                var destination = CreateBatchOutputPath(folder, source, mode == "compress" ? "_compressed" : "_bates");
                try
                {
                    if (mode == "compress")
                    {
                        var dpi = SelectedInt(_batchDpi, 150);
                        var quality = SelectedInt(_batchQuality, 82);
                        var progress = new Progress<PdfProfessionalToolProgress>(update =>
                        {
                            var fraction = update.TotalPages == 0 ? 0 : update.CompletedPages / (double)update.TotalPages;
                            _batchProgress.Value = ((index + fraction) / files.Length) * 100.0;
                            _batchStatus.Text = Path.GetFileName(source) + " · " + update.Stage;
                        });
                        var pages = await Task.Run(() =>
                            _tools.CompressPdf(source, destination, dpi, quality, progress, CancellationToken.None));
                        _batchLog.Add("SUCCESS · " + Path.GetFileName(source) + " · " + pages + " page(s) · " + destination);
                    }
                    else
                    {
                        var prefix = _batchPrefix.Text.Trim();
                        var matter = _batchMatter.Text.Trim();
                        var pages = await Task.Run(() =>
                            _tools.AddBatesNumbering(source, destination, prefix, nextBatesNumber, 6, matter));
                        _batchLog.Add("SUCCESS · " + Path.GetFileName(source) + " · " + pages + " page(s) · " + destination);
                        nextBatesNumber = checked(nextBatesNumber + pages);
                    }
                }
                catch (Exception ex)
                {
                    _batchLog.Add("FAILED · " + Path.GetFileName(source) + " · " + ex.Message);
                }

                _batchProgress.Value = ((index + 1.0) / files.Length) * 100.0;
            }

            _batchStatus.Text = "Batch completed · " + _batchLog.Count(item => item.StartsWith("SUCCESS", StringComparison.Ordinal)) +
                " succeeded · " + _batchLog.Count(item => item.StartsWith("FAILED", StringComparison.Ordinal)) + " failed.";
        }
        finally
        {
            _batchRun.IsEnabled = true;
        }
    }

    private static string CreateBatchOutputPath(string folder, string source, string suffix)
    {
        var name = Path.GetFileNameWithoutExtension(source) + suffix;
        var candidate = Path.Combine(folder, name + ".pdf");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(folder, name + "_" + index.ToString() + ".pdf");
            index++;
        }
        return candidate;
    }

    private void BrowseLegalSource_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseForPdf("Select a PDF for Bates stamping");
        if (path is not null)
        {
            _legalSource.Text = path;
            _legalOutput.Text = string.Empty;
        }
    }

    private void BrowseLegalOutput_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_legalSource.Text))
        {
            _legalStatus.Text = "Choose a source PDF first.";
            return;
        }
        _legalOutput.Text = BrowseForOutput(_legalSource.Text, "_bates") ?? _legalOutput.Text;
    }

    private async void ApplyLegalBates_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_legalSource.Text))
        {
            _legalStatus.Text = "Choose an existing source PDF.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_legalOutput.Text))
        {
            BrowseLegalOutput_Click(sender, e);
            if (string.IsNullOrWhiteSpace(_legalOutput.Text))
                return;
        }
        if (!long.TryParse(_legalStart.Text, out var start) ||
            !int.TryParse(_legalDigits.Text, out var digits))
        {
            _legalStatus.Text = "Enter valid starting number and digit count.";
            return;
        }

        _legalRun.IsEnabled = false;
        _legalStatus.Text = "Applying Bates identifiers locally…";
        try
        {
            var pages = await Task.Run(() => _tools.AddBatesNumbering(
                _legalSource.Text,
                _legalOutput.Text,
                _legalPrefix.Text,
                start,
                digits,
                _legalMatter.Text,
                _legalFooter.Text));
            _legalStatus.Text = "Legal copy created · " + pages + " page(s) stamped · Original unchanged.";
        }
        catch (Exception ex)
        {
            _legalStatus.Text = "Bates stamping failed: " + ex.Message;
        }
        finally
        {
            _legalRun.IsEnabled = true;
        }
    }
}
