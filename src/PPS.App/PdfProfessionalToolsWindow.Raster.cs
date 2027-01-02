using System;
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
    private TextBox _compressionSource = null!;
    private TextBox _compressionOutput = null!;
    private ComboBox _compressionDpi = null!;
    private ComboBox _compressionQuality = null!;
    private Button _compressionRun = null!;
    private ProgressBar _compressionProgress = null!;
    private TextBlock _compressionStatus = null!;

    private TextBox _redactionSource = null!;
    private TextBox _redactionOutput = null!;
    private TextBox _redactionTerms = null!;
    private ComboBox _redactionDpi = null!;
    private Button _redactionRun = null!;
    private ProgressBar _redactionProgress = null!;
    private TextBlock _redactionStatus = null!;

    private UIElement BuildCompressionContent()
    {
        var root = CreateContentStack();
        var section = CreateSection(
            "Reduce PDF file size",
            "Rebuild each page as a JPEG image at your selected resolution and quality. This is a visual compression workflow, not a lossless optimizer.");
        _compressionSource = CreateTextBox(readOnly: true);
        _compressionOutput = CreateTextBox(readOnly: true);
        AddPathField((Panel)section.Tag, "Source PDF", _compressionSource, BrowseCompressionSource_Click);
        AddPathField((Panel)section.Tag, "Save compressed copy", _compressionOutput, BrowseCompressionOutput_Click);

        _compressionDpi = CreateCombo(("96 DPI · smallest", 96), ("120 DPI", 120), ("150 DPI · balanced", 150), ("200 DPI · sharper", 200), ("300 DPI · high detail", 300));
        _compressionDpi.SelectedIndex = 2;
        _compressionQuality = CreateCombo(("65 · smaller file", 65), ("75", 75), ("82 · balanced", 82), ("90 · high quality", 90), ("95 · very high quality", 95));
        _compressionQuality.SelectedIndex = 2;
        AddComboField((Panel)section.Tag, "Page resolution", _compressionDpi);
        AddComboField((Panel)section.Tag, "JPEG image quality", _compressionQuality);

        AddToSection(section, CreateNotice(
            "Important: raster compression flattens selectable text, vector artwork, forms, annotations, layers and digital signatures into page images. Use it for sharing or archiving when a smaller visual copy matters more than editability. Keep the original PDF."));
        _compressionProgress = new ProgressBar { Height = 7, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 12, 0, 8) };
        AddToSection(section, _compressionProgress);
        _compressionRun = CreateButton("Compress PDF", Compress_Click, primary: true);
        AddToSection(section, _compressionRun);
        _compressionStatus = CreateStatusText("Choose a source PDF and an output filename.");
        AddToSection(section, _compressionStatus);
        root.Children.Add(section);
        return WrapContent(root);
    }

    private UIElement BuildRedactionContent()
    {
        var root = CreateContentStack();
        var section = CreateSection(
            "Secure text redaction",
            "Search exact selectable-text words or phrases and permanently remove the matched page pixels from a fresh, image-only PDF.");
        _redactionSource = CreateTextBox(readOnly: true);
        _redactionOutput = CreateTextBox(readOnly: true);
        _redactionTerms = CreateTextBox(multiLine: true);
        _redactionTerms.Height = 104;
        _redactionTerms.ToolTip = "Enter one word or phrase per line.";
        AddPathField((Panel)section.Tag, "Source PDF", _redactionSource, BrowseRedactionSource_Click);
        AddField((Panel)section.Tag, "Terms to redact · one per line", _redactionTerms);
        AddPathField((Panel)section.Tag, "Save sanitized copy", _redactionOutput, BrowseRedactionOutput_Click);

        _redactionDpi = CreateCombo(("150 DPI", 150), ("200 DPI · recommended", 200), ("300 DPI · high detail", 300));
        _redactionDpi.SelectedIndex = 1;
        AddComboField((Panel)section.Tag, "Sanitized page resolution", _redactionDpi);

        AddToSection(section, CreateNotice(
            "Security behaviour: every page is rasterized and the black masks are burned into the pixel data before PDF creation. The output does not contain the original selectable text, page content streams, form fields, annotations, attachments or signatures. This operation searches selectable text only; scanned-image text must be OCR-processed first. Review every page of the output before disclosure."));
        _redactionProgress = new ProgressBar { Height = 7, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 12, 0, 8) };
        AddToSection(section, _redactionProgress);
        _redactionRun = CreateButton("Redact and Create Sanitized PDF", Redact_Click, primary: true);
        AddToSection(section, _redactionRun);
        _redactionStatus = CreateStatusText("No source or redaction terms selected.");
        AddToSection(section, _redactionStatus);
        root.Children.Add(section);
        return WrapContent(root);
    }

    private TextBlock CreateNotice(string text)
    {
        var notice = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 10.5,
            LineHeight = 17,
            Margin = new Thickness(0, 8, 0, 2)
        };
        notice.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        return notice;
    }

    private TextBlock CreateStatusText(string text)
    {
        var status = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            FontSize = 10.5
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return status;
    }

    private void BrowseCompressionSource_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseForPdf("Select a PDF to compress");
        if (path is not null)
        {
            _compressionSource.Text = path;
            _compressionOutput.Text = string.Empty;
        }
    }

    private void BrowseCompressionOutput_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_compressionSource.Text))
        {
            _compressionStatus.Text = "Choose a source PDF first.";
            return;
        }
        _compressionOutput.Text = BrowseForOutput(_compressionSource.Text, "_compressed") ?? _compressionOutput.Text;
    }

    private async void Compress_Click(object sender, RoutedEventArgs e)
    {
        var source = _compressionSource.Text;
        if (!File.Exists(source))
        {
            _compressionStatus.Text = "Choose an existing source PDF.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_compressionOutput.Text))
        {
            BrowseCompressionOutput_Click(sender, e);
            if (string.IsNullOrWhiteSpace(_compressionOutput.Text))
                return;
        }

        var destination = _compressionOutput.Text;
        var dpi = SelectedInt(_compressionDpi, 150);
        var quality = SelectedInt(_compressionQuality, 82);
        var originalBytes = new FileInfo(source).Length;
        _compressionRun.IsEnabled = false;
        _compressionProgress.Value = 0;
        _compressionStatus.Text = "Rendering and compressing pages locally…";

        try
        {
            var progress = new Progress<PdfProfessionalToolProgress>(update =>
            {
                _compressionProgress.Value = update.TotalPages == 0 ? 0 :
                    update.CompletedPages * 100.0 / update.TotalPages;
                _compressionStatus.Text = update.Stage;
            });
            var pages = await Task.Run(() =>
                _tools.CompressPdf(source, destination, dpi, quality, progress, CancellationToken.None));
            var compressedBytes = new FileInfo(destination).Length;
            var difference = originalBytes - compressedBytes;
            var sizeText = difference > 0
                ? "Reduced by " + FormatSize(difference)
                : "Output is " + FormatSize(-difference) + " larger than the source";
            _compressionProgress.Value = 100;
            _compressionStatus.Text = "Completed · " + pages + " page(s) · " +
                FormatSize(originalBytes) + " → " + FormatSize(compressedBytes) + " · " + sizeText +
                " · Original file unchanged.";
        }
        catch (Exception ex)
        {
            _compressionStatus.Text = "Compression failed: " + ex.Message;
        }
        finally
        {
            _compressionRun.IsEnabled = true;
        }
    }

    private void BrowseRedactionSource_Click(object sender, RoutedEventArgs e)
    {
        var path = BrowseForPdf("Select a PDF for secure redaction");
        if (path is not null)
        {
            _redactionSource.Text = path;
            _redactionOutput.Text = string.Empty;
        }
    }

    private void BrowseRedactionOutput_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_redactionSource.Text))
        {
            _redactionStatus.Text = "Choose a source PDF first.";
            return;
        }
        _redactionOutput.Text = BrowseForOutput(_redactionSource.Text, "_redacted") ?? _redactionOutput.Text;
    }

    private async void Redact_Click(object sender, RoutedEventArgs e)
    {
        var source = _redactionSource.Text;
        if (!File.Exists(source))
        {
            _redactionStatus.Text = "Choose an existing source PDF.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_redactionOutput.Text))
        {
            BrowseRedactionOutput_Click(sender, e);
            if (string.IsNullOrWhiteSpace(_redactionOutput.Text))
                return;
        }

        var terms = _redactionTerms.Text.Split(
            new[] { '\r', '\n', ',' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            _redactionStatus.Text = "Enter one or more words or phrases to redact.";
            return;
        }

        var answer = MessageBox.Show(
            this,
            "PPS will create a new image-only PDF. Original selectable text, annotations, forms, attachments and signatures will not be retained. The source PDF will remain unchanged.\n\nContinue with secure redaction?",
            "Confirm secure redaction",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
            return;

        _redactionRun.IsEnabled = false;
        _redactionProgress.Value = 0;
        _redactionStatus.Text = "Searching selectable text and sanitizing page images locally…";
        try
        {
            var progress = new Progress<PdfProfessionalToolProgress>(update =>
            {
                _redactionProgress.Value = update.TotalPages == 0 ? 0 :
                    update.CompletedPages * 100.0 / update.TotalPages;
                _redactionStatus.Text = update.Stage;
            });
            var matches = await Task.Run(() =>
                _tools.RedactSelectableText(
                    source, _redactionOutput.Text, terms, SelectedInt(_redactionDpi, 200),
                    progress, CancellationToken.None));
            _redactionProgress.Value = 100;
            _redactionStatus.Text = "Sanitized copy created · " + matches +
                " selectable-text occurrence(s) redacted · Review the complete output before sharing. Original unchanged.";
        }
        catch (Exception ex)
        {
            _redactionStatus.Text = "Redaction failed: " + ex.Message;
        }
        finally
        {
            _redactionRun.IsEnabled = true;
        }
    }
}
