using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using PPS.App.Services;

namespace PPS.App;

public partial class PdfSnapshotPreviewWindow : Window
{
    private readonly BitmapSource _snapshot;
    private readonly int _pageNumber;
    private readonly string _selectionKind;
    private readonly string _documentPath;

    public PdfSnapshotPreviewWindow(
        BitmapSource snapshot,
        int pageNumber,
        string selectionKind,
        string documentPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (pageNumber < 1)
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (string.IsNullOrWhiteSpace(selectionKind))
            throw new ArgumentException("A selection type is required.", nameof(selectionKind));
        if (string.IsNullOrWhiteSpace(documentPath))
            throw new ArgumentException("A source document path is required.", nameof(documentPath));

        InitializeComponent();

        if (snapshot.CanFreeze && !snapshot.IsFrozen)
            snapshot.Freeze();

        _snapshot = snapshot;
        _pageNumber = pageNumber;
        _selectionKind = selectionKind;
        _documentPath = Path.GetFullPath(documentPath);

        Title = $"PPS - Snapshot Preview - Page {pageNumber}";
        SnapshotImage.Source = _snapshot;
        SnapshotDescriptionText.Text =
            $"Review the {selectionKind.ToLowerInvariant()} before copying or saving.";
        SnapshotPageText.Text = $"PAGE {pageNumber}";
        SnapshotDimensionsText.Text =
            $"{_snapshot.PixelWidth:N0} × {_snapshot.PixelHeight:N0} px · " +
            $"{_snapshot.DpiX:0} × {_snapshot.DpiY:0} DPI";
    }

    private void AddToLibrary_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var item = PdfSnapshotLibraryService.Save(
                _snapshot,
                _documentPath,
                _pageNumber,
                _selectionKind);

            SnapshotStatusText.Text =
                $"Added to local Snapshot Library · {item.DocumentName} · Page {_pageNumber}";
            AddToLibraryButton.IsEnabled = false;
            AddToLibraryButton.Content = "Added to Library";
        }
        catch (Exception ex)
        {
            SnapshotStatusText.Text = $"Could not add snapshot to the local library: {ex.Message}";
        }
    }

    private void CopyImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetImage(_snapshot);
            SnapshotStatusText.Text = "Copied to the Windows clipboard · Paste into Word, Paint or another app.";
        }
        catch (Exception ex)
        {
            SnapshotStatusText.Text = $"Could not copy the snapshot: {ex.Message}";
        }
    }

    private void SavePng_Click(object sender, RoutedEventArgs e) =>
        SaveSnapshot(useJpeg: false);

    private void SaveJpeg_Click(object sender, RoutedEventArgs e) =>
        SaveSnapshot(useJpeg: true);

    private void SaveSnapshot(bool useJpeg)
    {
        var extension = useJpeg ? ".jpg" : ".png";
        var formatName = useJpeg ? "JPEG" : "PNG";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"Save snapshot as {formatName}",
            Filter = useJpeg
                ? "JPEG image (*.jpg;*.jpeg)|*.jpg;*.jpeg"
                : "PNG image (*.png)|*.png",
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"PPS-Page-{_pageNumber}-{_selectionKind.Replace(' ', '-')}-Snapshot{extension}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };

        if (ShowDialog(dialog) != true)
            return;

        try
        {
            BitmapEncoder encoder;
            if (useJpeg)
            {
                encoder = new JpegBitmapEncoder { QualityLevel = 95 };
            }
            else
            {
                encoder = new PngBitmapEncoder();
            }

            encoder.Frames.Add(BitmapFrame.Create(_snapshot));

            using var stream = new FileStream(
                dialog.FileName,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None);
            encoder.Save(stream);

            SnapshotStatusText.Text =
                $"Saved {formatName} · {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            SnapshotStatusText.Text = $"Could not save the snapshot: {ex.Message}";
        }
    }

    private bool? ShowDialog(Microsoft.Win32.SaveFileDialog dialog) =>
        dialog.ShowDialog(this);

    private void ClosePreview_Click(object sender, RoutedEventArgs e) =>
        Close();
}
