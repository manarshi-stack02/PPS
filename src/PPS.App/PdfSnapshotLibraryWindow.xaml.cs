using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using PPS.App.Services;

namespace PPS.App;

public partial class PdfSnapshotLibraryWindow : Window
{
    private readonly ObservableCollection<PdfSnapshotLibraryItem> _items = [];
    private BitmapSource? _selectedBitmap;

    public PdfSnapshotLibraryWindow()
    {
        InitializeComponent();
        SnapshotsListBox.ItemsSource = _items;
        Loaded += (_, _) => RefreshSnapshots();
    }

    private PdfSnapshotLibraryItem? SelectedItem =>
        SnapshotsListBox.SelectedItem as PdfSnapshotLibraryItem;

    private void RefreshSnapshots()
    {
        try
        {
            var selectedId = SelectedItem?.Id;
            var entries = PdfSnapshotLibraryService.GetAll();

            _items.Clear();
            foreach (var entry in entries)
                _items.Add(entry);

            SnapshotCountText.Text = _items.Count.ToString();
            EmptyLibraryText.Visibility = _items.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            var selected = selectedId is null
                ? null
                : _items.FirstOrDefault(item => item.Id == selectedId);

            SnapshotsListBox.SelectedItem = selected ?? _items.FirstOrDefault();

            if (SnapshotsListBox.SelectedItem is null)
                ClearSelectionPreview();

            LibraryStatusText.Text = _items.Count == 0
                ? "No snapshots saved yet · Add a capture from Snapshot Preview."
                : $"{_items.Count:N0} saved capture(s) · Stored locally on this PC.";
        }
        catch (Exception ex)
        {
            ClearSelectionPreview();
            LibraryStatusText.Text = $"Could not load the local Snapshot Library: {ex.Message}";
        }
    }

    private void SnapshotsListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (SelectedItem is not { } item)
        {
            ClearSelectionPreview();
            return;
        }

        try
        {
            var imagePath = PdfSnapshotLibraryService.ResolveImagePath(item);
            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();

            _selectedBitmap = bitmap;
            SelectedSnapshotImage.Source = bitmap;
            SelectSnapshotHint.Visibility = Visibility.Collapsed;
            LibraryStatusText.Text =
                $"{item.DocumentName} · Page {item.PageNumber} · {item.DimensionsLabel} · " +
                $"{item.CreatedLabel}";
        }
        catch (Exception ex)
        {
            ClearSelectionPreview();
            LibraryStatusText.Text = $"Could not open this snapshot: {ex.Message}";
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBitmap is null)
            return;

        try
        {
            Clipboard.SetImage(_selectedBitmap);
            LibraryStatusText.Text = "Snapshot copied to the Windows clipboard.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not copy snapshot: {ex.Message}";
        }
    }

    private void SavePng_Click(object sender, RoutedEventArgs e) =>
        SaveSelectedSnapshot(useJpeg: false);

    private void SaveJpeg_Click(object sender, RoutedEventArgs e) =>
        SaveSelectedSnapshot(useJpeg: true);

    private void SaveSelectedSnapshot(bool useJpeg)
    {
        if (_selectedBitmap is null || SelectedItem is not { } item)
            return;

        var extension = useJpeg ? ".jpg" : ".png";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = useJpeg ? "Save snapshot as JPEG" : "Save snapshot as PNG",
            Filter = useJpeg
                ? "JPEG image (*.jpg;*.jpeg)|*.jpg;*.jpeg"
                : "PNG image (*.png)|*.png",
            DefaultExt = extension,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"PPS-Page-{item.PageNumber}-Snapshot{extension}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            BitmapEncoder encoder = useJpeg
                ? new JpegBitmapEncoder { QualityLevel = 95 }
                : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(_selectedBitmap));

            using var stream = new FileStream(
                dialog.FileName,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None);
            encoder.Save(stream);

            LibraryStatusText.Text = $"Saved {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not save snapshot: {ex.Message}";
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is not { } item)
            return;

        var answer = MessageBox.Show(
            this,
            $"Delete this saved snapshot from the local library?\n\n{item.DocumentName} · Page {item.PageNumber}\n\nThe source PDF will not be changed.",
            "Delete snapshot",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
            return;

        try
        {
            var deletedId = item.Id;
            PdfSnapshotLibraryService.Delete(deletedId);
            _selectedBitmap = null;
            SelectedSnapshotImage.Source = null;
            RefreshSnapshots();
            LibraryStatusText.Text = "Snapshot deleted from the local library.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not delete snapshot: {ex.Message}";
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) =>
        RefreshSnapshots();

    private void ClearSelectionPreview()
    {
        _selectedBitmap = null;
        SelectedSnapshotImage.Source = null;
        SelectSnapshotHint.Visibility = Visibility.Visible;
    }

    private void Close_Click(object sender, RoutedEventArgs e) =>
        Close();
}
