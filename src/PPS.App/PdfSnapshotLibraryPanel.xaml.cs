using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PPS.App.Services;

namespace PPS.App;

public partial class PdfSnapshotLibraryPanel : UserControl
{
    private enum SnapshotSortMode
    {
        NewestFirst,
        OldestFirst,
        TitleAscending,
        SourcePdfAscending
    }

    private readonly ObservableCollection<PdfSnapshotLibraryItem> _items = [];
    private readonly List<PdfSnapshotLibraryItem> _allItems = [];
    private BitmapSource? _selectedBitmap;
    private bool _favoritesOnly;
    private bool _needsRepairOnly;
    private bool _isRefreshingSourcePdfFilters;
    private string _sourcePdfFilterPath = string.Empty;
    private bool _isRefreshingSelectionKindFilters;
    private string _selectionKindFilter = string.Empty;
    private SnapshotSortMode _sortMode = SnapshotSortMode.NewestFirst;

    public event EventHandler? CloseRequested;
    public event Action<string, int>? OpenSourceRequested;

    public PdfSnapshotLibraryPanel()
    {
        InitializeComponent();
        SnapshotsListBox.ItemsSource = _items;
        SearchPlaceholderPanel.Visibility = Visibility.Visible;
        SetSelectionControlsEnabled(false);
        Loaded += (_, _) => RefreshSnapshots();
    }

    public void RefreshLibrary() => RefreshSnapshots();

    private PdfSnapshotLibraryItem? SelectedItem =>
        SnapshotsListBox.SelectedItem as PdfSnapshotLibraryItem;

    private void RefreshSnapshots()
    {
        try
        {
            var selectedId = SelectedItem?.Id;
            var entries = PdfSnapshotLibraryService.GetAll();

            _allItems.Clear();
            _allItems.AddRange(entries);
            RefreshSourcePdfFilterOptions();
            RefreshSelectionKindFilterOptions();
            ApplyFilter(selectedId);

            LibraryStatusText.Text = _allItems.Count == 0
                ? "No snapshots saved yet · Add a capture from Snapshot Preview."
                : $"{_allItems.Count:N0} saved capture(s) · Stored locally on this PC.";
        }
        catch (Exception ex)
        {
            _allItems.Clear();
            RefreshSourcePdfFilterOptions();
            RefreshSelectionKindFilterOptions();
            _items.Clear();
            ClearSelectionPreview();
            SnapshotCountText.Text = "0";
            EmptyLibraryText.Text = "The Snapshot Library could not be loaded.";
            EmptyLibraryText.Visibility = Visibility.Visible;
            LibraryStatusText.Text = $"Could not load the local Snapshot Library: {ex.Message}";
        }
    }

    private void RefreshSourcePdfFilterOptions()
    {
        var previousPath = _sourcePdfFilterPath;
        _isRefreshingSourcePdfFilters = true;

        try
        {
            SourcePdfFilterComboBox.Items.Clear();
            SourcePdfFilterComboBox.Items.Add(new ComboBoxItem
            {
                Content = "All source PDFs",
                Tag = string.Empty
            });

            var sources = _allItems
                .Where(item => !string.IsNullOrWhiteSpace(item.DocumentPath))
                .GroupBy(item => item.DocumentPath, StringComparer.OrdinalIgnoreCase)
                .Select(group => new
                {
                    Path = group.First().DocumentPath,
                    Item = group.First(),
                    Count = group.Count()
                })
                .OrderBy(source => source.Item.DocumentName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(source => source.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var source in sources)
            {
                var parentDirectory = string.Empty;
                try
                {
                    parentDirectory = Path.GetFileName(
                        Path.GetDirectoryName(source.Path) ?? string.Empty);
                }
                catch (ArgumentException)
                {
                    // The full path remains available in the option tooltip.
                }

                var displayName = string.IsNullOrWhiteSpace(parentDirectory)
                    ? source.Item.DocumentName
                    : $"{source.Item.DocumentName} · {parentDirectory}";

                SourcePdfFilterComboBox.Items.Add(new ComboBoxItem
                {
                    Content = $"{displayName} ({source.Count:N0})",
                    Tag = source.Path,
                    ToolTip = source.Path
                });
            }

            var selectedOption = SourcePdfFilterComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(option =>
                    string.Equals(option.Tag as string, previousPath, StringComparison.OrdinalIgnoreCase));

            SourcePdfFilterComboBox.SelectedItem =
                selectedOption ?? SourcePdfFilterComboBox.Items[0];
            _sourcePdfFilterPath = selectedOption?.Tag as string ?? string.Empty;
        }
        finally
        {
            _isRefreshingSourcePdfFilters = false;
        }
    }

    private void RefreshSelectionKindFilterOptions()
    {
        var previousSelectionKind = _selectionKindFilter;
        _isRefreshingSelectionKindFilters = true;

        try
        {
            SelectionKindFilterComboBox.Items.Clear();
            SelectionKindFilterComboBox.Items.Add(new ComboBoxItem
            {
                Content = "All capture types",
                Tag = string.Empty
            });

            var kinds = _allItems
                .Where(item => !string.IsNullOrWhiteSpace(item.SelectionKind))
                .GroupBy(item => item.SelectionKind.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(group => new
                {
                    Kind = group.First().SelectionKind.Trim(),
                    Count = group.Count()
                })
                .OrderBy(entry => entry.Kind, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            foreach (var kind in kinds)
            {
                SelectionKindFilterComboBox.Items.Add(new ComboBoxItem
                {
                    Content = $"{kind.Kind} ({kind.Count:N0})",
                    Tag = kind.Kind
                });
            }

            var selectedOption = SelectionKindFilterComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(option =>
                    string.Equals(
                        option.Tag as string,
                        previousSelectionKind,
                        StringComparison.OrdinalIgnoreCase));

            SelectionKindFilterComboBox.SelectedItem =
                selectedOption ?? SelectionKindFilterComboBox.Items[0];
            _selectionKindFilter = selectedOption?.Tag as string ?? string.Empty;
        }
        finally
        {
            _isRefreshingSelectionKindFilters = false;
        }
    }

    private void ApplyFilter(string? preferredSelectionId = null)
    {
        var query = SearchTextBox.Text?.Trim() ?? string.Empty;
        var matching = _allItems.Where(item =>
            (!_favoritesOnly || item.IsFavorite) &&
            (!_needsRepairOnly || item.NeedsRepair) &&
            (string.IsNullOrWhiteSpace(_sourcePdfFilterPath) ||
             string.Equals(item.DocumentPath, _sourcePdfFilterPath, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(_selectionKindFilter) ||
             string.Equals(item.SelectionKind?.Trim(), _selectionKindFilter, StringComparison.OrdinalIgnoreCase)) &&
            MatchesSearch(item, query));

        // Favorites remain pinned at the top; the selected order applies within each group.
        IOrderedEnumerable<PdfSnapshotLibraryItem> ordered = _sortMode switch
        {
            SnapshotSortMode.OldestFirst => matching
                .OrderByDescending(item => item.IsFavorite)
                .ThenBy(item => item.CreatedUtc)
                .ThenBy(item => item.DisplayTitle, StringComparer.CurrentCultureIgnoreCase),
            SnapshotSortMode.TitleAscending => matching
                .OrderByDescending(item => item.IsFavorite)
                .ThenBy(item => item.DisplayTitle, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(item => item.CreatedUtc),
            SnapshotSortMode.SourcePdfAscending => matching
                .OrderByDescending(item => item.IsFavorite)
                .ThenBy(item => item.DocumentName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.PageNumber)
                .ThenByDescending(item => item.CreatedUtc),
            _ => matching
                .OrderByDescending(item => item.IsFavorite)
                .ThenByDescending(item => item.CreatedUtc)
        };
        var filtered = ordered.ToArray();

        FavoritesFilterButton.Style = (Style)FindResource(
            _favoritesOnly
                ? "SnapshotLibraryPrimaryButtonStyle"
                : "SnapshotLibrarySecondaryButtonStyle");
        NeedsRepairFilterButton.Style = (Style)FindResource(
            _needsRepairOnly
                ? "SnapshotLibraryPrimaryButtonStyle"
                : "SnapshotLibrarySecondaryButtonStyle");

        _items.Clear();
        foreach (var entry in filtered)
            _items.Add(entry);

        SnapshotCountText.Text = filtered.Length == _allItems.Count
            ? filtered.Length.ToString()
            : $"{filtered.Length}/{_allItems.Count}";

        EmptyLibraryText.Text = _allItems.Count == 0
            ? "No saved snapshots yet. Use Add to Library in Snapshot Preview."
            : (!string.IsNullOrWhiteSpace(_sourcePdfFilterPath) ||
               !string.IsNullOrWhiteSpace(_selectionKindFilter))
                ? "No captures match the current filter selections."
                : _needsRepairOnly && _favoritesOnly
                ? "No favorite snapshots currently need repair."
                : _needsRepairOnly
                    ? "No missing or damaged snapshots found. Run Storage to refresh integrity results."
                    : _favoritesOnly && !string.IsNullOrWhiteSpace(query)
                        ? "No favorite snapshots match your search."
                        : _favoritesOnly
                            ? "No favorites yet. Select a capture and mark it as a favorite."
                            : "No snapshots match your search.";
        EmptyLibraryText.Visibility = filtered.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        var selected = preferredSelectionId is null
            ? null
            : _items.FirstOrDefault(item => item.Id == preferredSelectionId);
        SnapshotsListBox.SelectedItem = selected ?? _items.FirstOrDefault();

        if (SnapshotsListBox.SelectedItem is null)
            ClearSelectionPreview();
    }

    private static bool MatchesSearch(PdfSnapshotLibraryItem item, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        return item.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.DocumentName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (item.Notes ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.SelectionKind.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (item.Tags ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase) ||
               item.PageNumber.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void SearchTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        SearchPlaceholderPanel.Visibility = string.IsNullOrEmpty(SearchTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyFilter(SelectedItem?.Id);
    }

    private void SourcePdfFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _isRefreshingSourcePdfFilters)
            return;

        var selectedOption = SourcePdfFilterComboBox.SelectedItem as ComboBoxItem;
        _sourcePdfFilterPath = selectedOption?.Tag as string ?? string.Empty;

        ApplyFilter(SelectedItem?.Id);
        LibraryStatusText.Text = string.IsNullOrWhiteSpace(_sourcePdfFilterPath)
            ? "Showing captures from all source PDFs."
            : $"Showing captures from {Path.GetFileName(_sourcePdfFilterPath)}.";
    }

    private void SelectionKindFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _isRefreshingSelectionKindFilters)
            return;

        var selectedOption = SelectionKindFilterComboBox.SelectedItem as ComboBoxItem;
        _selectionKindFilter = selectedOption?.Tag as string ?? string.Empty;

        ApplyFilter(SelectedItem?.Id);
        LibraryStatusText.Text = string.IsNullOrWhiteSpace(_selectionKindFilter)
            ? "Showing captures of all types."
            : $"Showing {_selectionKindFilter} captures.";
    }

    private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        _sortMode = SortComboBox.SelectedIndex switch
        {
            1 => SnapshotSortMode.OldestFirst,
            2 => SnapshotSortMode.TitleAscending,
            3 => SnapshotSortMode.SourcePdfAscending,
            _ => SnapshotSortMode.NewestFirst
        };

        ApplyFilter(SelectedItem?.Id);
        LibraryStatusText.Text = _sortMode switch
        {
            SnapshotSortMode.OldestFirst => "Sorted by oldest capture first · Favorites remain pinned.",
            SnapshotSortMode.TitleAscending => "Sorted by title A–Z · Favorites remain pinned.",
            SnapshotSortMode.SourcePdfAscending => "Sorted by source PDF A–Z, then page number · Favorites remain pinned.",
            _ => "Sorted by newest capture first · Favorites remain pinned."
        };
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
            if (!File.Exists(imagePath))
            {
                ShowUnavailableSnapshot(
                    item,
                    "Snapshot image missing",
                    "This capture is still in your library, but its PNG file is missing. " +
                    "Use Restore and select a backup containing this capture to recover it.");

                LibraryStatusText.Text =
                    $"Image missing · {item.DisplayTitle} · Restore a backup to recover this capture.";
                return;
            }

            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();

            _selectedBitmap = bitmap;
            SelectedSnapshotImage.Source = bitmap;
            EmptyPreviewPanel.Visibility = Visibility.Collapsed;
            SetSelectionControlsEnabled(true);
            SnapshotTitleTextBox.Text = string.IsNullOrWhiteSpace(item.Title)
                ? item.DisplayTitle
                : item.Title;
            SnapshotNotesTextBox.Text = item.Notes ?? string.Empty;
            SnapshotTagsTextBox.Text = item.Tags ?? string.Empty;
            UpdateFavoriteToggle(item);
            LibraryStatusText.Text =
                $"{item.DocumentName} · Page {item.PageNumber} · {item.DimensionsLabel} · " +
                $"{item.CreatedLabel}";
        }
        catch (Exception ex)
        {
            ShowUnavailableSnapshot(
                item,
                "Snapshot image unavailable",
                "The saved PNG could not be opened. It may be damaged or inaccessible. " +
                "Use Restore and select a valid backup to recover it.");

            LibraryStatusText.Text =
                $"Could not open {item.DisplayTitle}: {ex.Message} · Check Storage or restore a backup.";
        }
    }

    private void ShowUnavailableSnapshot(
        PdfSnapshotLibraryItem item,
        string heading,
        string message)
    {
        _selectedBitmap = null;
        SelectedSnapshotImage.Source = null;
        EmptyPreviewPanel.Visibility = Visibility.Visible;
        EmptyPreviewTitle.Text = heading;
        EmptyPreviewMessage.Text = message;

        SnapshotTitleTextBox.Text = string.IsNullOrWhiteSpace(item.Title)
            ? item.DisplayTitle
            : item.Title;
        SnapshotNotesTextBox.Text = item.Notes ?? string.Empty;
        SnapshotTagsTextBox.Text = item.Tags ?? string.Empty;
        UpdateFavoriteToggle(item);

        SetSelectionControlsEnabled(true);
        CopyButton.IsEnabled = false;
        SavePngButton.IsEnabled = false;
        SaveJpegButton.IsEnabled = false;
    }

    private void SaveDetails_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is not { } item)
            return;

        var title = SnapshotTitleTextBox.Text?.Trim() ?? string.Empty;
        var notes = SnapshotNotesTextBox.Text ?? string.Empty;
        string tags;
        try
        {
            tags = PdfSnapshotLibraryService.NormalizeTags(SnapshotTagsTextBox.Text);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            LibraryStatusText.Text = ex.Message;
            SnapshotTagsTextBox.Focus();
            return;
        }
        if (string.IsNullOrWhiteSpace(title))
        {
            LibraryStatusText.Text = "Enter a title before saving snapshot details.";
            SnapshotTitleTextBox.Focus();
            return;
        }

        try
        {
            PdfSnapshotLibraryService.UpdateDetails(item.Id, title, notes, tags);
            item.Title = title;
            item.Notes = notes;
            item.Tags = tags;
            SnapshotTagsTextBox.Text = tags;
            ApplyFilter(item.Id);
            LibraryStatusText.Text = "Snapshot title, notes and tags saved locally.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not save snapshot details: {ex.Message}";
        }
    }

    private void OpenSource_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is not { } item)
            return;

        if (string.IsNullOrWhiteSpace(item.DocumentPath) || !File.Exists(item.DocumentPath))
        {
            LibraryStatusText.Text =
                $"The original PDF is no longer available at its saved location: {item.DocumentPath}";
            OpenSourceButton.IsEnabled = false;
            return;
        }

        LibraryStatusText.Text =
            $"Opening {item.DocumentName} at page {item.PageNumber}...";
        OpenSourceRequested?.Invoke(item.DocumentPath, item.PageNumber);
    }

    private void FavoritesFilter_Click(object sender, RoutedEventArgs e)
    {
        _favoritesOnly = !_favoritesOnly;
        ApplyFilter(SelectedItem?.Id);
        LibraryStatusText.Text = _favoritesOnly
            ? "Showing favorite snapshots only."
            : "Favorite filter cleared.";
    }

    private void NeedsRepairFilter_Click(object sender, RoutedEventArgs e)
    {
        _needsRepairOnly = !_needsRepairOnly;
        ApplyFilter(SelectedItem?.Id);
        LibraryStatusText.Text = _needsRepairOnly
            ? "Showing missing or damaged snapshots · Run Storage to refresh integrity results."
            : "Needs Repair filter cleared.";
    }

    private void FavoriteToggle_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem is not { } item)
            return;

        try
        {
            var isFavorite = !item.IsFavorite;
            PdfSnapshotLibraryService.SetFavorite(item.Id, isFavorite);
            item.IsFavorite = isFavorite;
            UpdateFavoriteToggle(item);
            ApplyFilter(item.Id);
            LibraryStatusText.Text = isFavorite
                ? "Snapshot added to Favorites."
                : "Snapshot removed from Favorites.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not update favorite status: {ex.Message}";
        }
    }

    private void UpdateFavoriteToggle(PdfSnapshotLibraryItem item)
    {
        FavoriteToggleLabel.Text = item.IsFavorite ? "Favorited" : "Add Favorite";
        FavoriteToggleButton.Style = (Style)FindResource(
            item.IsFavorite
                ? "SnapshotLibraryPrimaryButtonStyle"
                : "SnapshotLibrarySecondaryButtonStyle");
        FavoriteToggleButton.ToolTip = item.IsFavorite
            ? "Remove this capture from Favorites"
            : "Mark this capture as a favorite";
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

        var owner = Window.GetWindow(this);
        var dialogResult = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (dialogResult != true)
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

        var owner = Window.GetWindow(this);
        var message = $"Delete this saved snapshot from the local library?\n\n{item.DisplayTitle}\n{item.DocumentName}\n\nThe source PDF will not be changed.";
        var answer = owner is null
            ? MessageBox.Show(message, "Delete snapshot", MessageBoxButton.YesNo, MessageBoxImage.Warning)
            : MessageBox.Show(owner, message, "Delete snapshot", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
            return;

        try
        {
            PdfSnapshotLibraryService.Delete(item.Id);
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

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var availableItems = PdfSnapshotLibraryService.GetAll();
            if (availableItems.Count == 0)
            {
                LibraryStatusText.Text = "There are no saved snapshots to back up.";
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Back up PPS Snapshot Library",
                Filter = "PPS Snapshot Backup (*.ppsnapshots)|*.ppsnapshots|ZIP archive (*.zip)|*.zip",
                DefaultExt = ".ppsnapshots",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = $"PPS-Snapshot-Library-Backup-{DateTime.Now:yyyyMMdd-HHmm}",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };

            var owner = Window.GetWindow(this);
            var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (result != true)
                return;

            var count = PdfSnapshotLibraryService.ExportArchive(dialog.FileName);
            LibraryStatusText.Text =
                $"Backed up {count:N0} snapshot(s) · Original PDF files are not included.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not back up Snapshot Library: {ex.Message}";
        }
    }

    private void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Restore PPS Snapshot Library",
            Filter = "PPS Snapshot Backup (*.ppsnapshots;*.zip)|*.ppsnapshots;*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        var owner = Window.GetWindow(this);
        var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (result != true)
            return;

        PdfSnapshotArchivePreview preview;
        try
        {
            preview = PdfSnapshotLibraryService.InspectArchive(dialog.FileName);
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Backup verification failed: {ex.Message}";
            return;
        }

        var checksumStatus = preview.ChecksumsVerified
            ? "Per-image SHA-256 checksums: Verified"
            : "Legacy schema-1 backup · Per-image SHA-256 checksums are not available";
        var imageStatus = preview.PngImagesValidated
            ? "PNG image decoding and dimension checks: Passed"
            : "PNG image decoding checks: Not completed";

        var confirmation =
            "Backup preflight completed\n\n" +
            $"Format: Schema {preview.SchemaVersion}\n" +
            $"Snapshots: {preview.SnapshotCount:N0}\n" +
            $"New captures to add: {preview.NewCount:N0}\n" +
            $"Missing/damaged images to repair: {preview.RepairedCount:N0}\n" +
            $"Existing captures to skip: {preview.SkippedCount:N0}\n" +
            $"Backup file: {FormatStorageSize(preview.ArchiveBytes)}\n" +
            $"Image data: {FormatStorageSize(preview.ImageBytes)}\n" +
            $"{checksumStatus}\n" +
            $"{imageStatus}\n\n" +
            "The preview does not modify your library. Continue with restore? " +
            "Existing titles, notes, tags and favorite states will be preserved. " +
            "The original PDF files are not included.";

        var answer = owner is null
            ? MessageBox.Show(confirmation, "Preview Snapshot Library Restore", MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(owner, confirmation, "Preview Snapshot Library Restore", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            LibraryStatusText.Text = "Backup verified · Restore cancelled · No library changes made.";
            return;
        }

        try
        {
            var importResult = PdfSnapshotLibraryService.ImportArchive(dialog.FileName);
            RefreshSnapshots();
            LibraryStatusText.Text =
                $"Restore complete · Added {importResult.ImportedCount:N0} · " +
                $"Repaired {importResult.RepairedCount:N0} missing/damaged image(s) · " +
                $"Skipped {importResult.SkippedCount:N0} already intact.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not restore Snapshot Library backup: {ex.Message}";
        }
    }

    private void Storage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var selectedId = SelectedItem?.Id;
            var storage = PdfSnapshotLibraryService.GetStorageInfo();
            var missingIds = storage.MissingSnapshotIds.ToHashSet(StringComparer.Ordinal);
            var damagedIds = storage.DamagedSnapshotIds.ToHashSet(StringComparer.Ordinal);

            foreach (var item in _allItems)
            {
                item.IsImageMissing = missingIds.Contains(item.Id);
                item.IsImageDamaged = damagedIds.Contains(item.Id);
            }

            ApplyFilter(selectedId);

            var summary =
                $"Indexed captures: {storage.SavedSnapshotCount:N0}\n" +
                $"Healthy images: {storage.HealthyImageCount:N0}\n" +
                $"Missing images: {storage.MissingImageCount:N0}\n" +
                $"Damaged images: {storage.DamagedImageCount:N0}\n" +
                $"PNG image files: {storage.ImageFileCount:N0}\n" +
                $"Image storage: {FormatStorageSize(storage.ImageBytes)}\n" +
                $"Unreferenced images: {storage.OrphanedImageCount:N0} " +
                $"({FormatStorageSize(storage.OrphanedImageBytes)})\n\n" +
                "Missing or damaged captures are retained and can be repaired by restoring a valid backup. " +
                "Unreferenced images are PNG files not linked to any Snapshot Library entry. " +
                "Cleanup will remove only unreferenced images.";

            var owner = Window.GetWindow(this);
            if (storage.OrphanedImageCount == 0)
            {
                if (owner is null)
                    MessageBox.Show(summary, "Snapshot Library Storage", MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    MessageBox.Show(owner, summary, "Snapshot Library Storage", MessageBoxButton.OK, MessageBoxImage.Information);

                LibraryStatusText.Text =
                    $"Storage scan · {storage.HealthyImageCount:N0} healthy · " +
                    $"{storage.MissingImageCount:N0} missing · {storage.DamagedImageCount:N0} damaged · " +
                    $"{FormatStorageSize(storage.ImageBytes)} · No orphaned images.";
                return;
                return;
            }

            var confirmation = summary +
                $"\n\nRemove the {storage.OrphanedImageCount:N0} unreferenced image(s) and free " +
                $"{FormatStorageSize(storage.OrphanedImageBytes)} of space?";

            var answer = owner is null
                ? MessageBox.Show(confirmation, "Clean Snapshot Library Storage", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                : MessageBox.Show(owner, confirmation, "Clean Snapshot Library Storage", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
            {
                LibraryStatusText.Text = "Storage review complete · No files were removed.";
                return;
            }

            var cleanup = PdfSnapshotLibraryService.RemoveOrphanedImages();
            RefreshSnapshots();
            LibraryStatusText.Text =
                $"Storage cleanup · Removed {cleanup.DeletedImageCount:N0} orphaned image(s) · " +
                $"Freed {FormatStorageSize(cleanup.FreedBytes)}.";
        }
        catch (Exception ex)
        {
            LibraryStatusText.Text = $"Could not review or clean Snapshot Library storage: {ex.Message}";
        }
    }

    private static string FormatStorageSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = Math.Max(0, bytes);
        var unitIndex = 0;

        while (size >= 1024 && unitIndex < units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        return $"{size:0.##} {units[unitIndex]}";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) =>
        RefreshSnapshots();

    private void ClearSelectionPreview()
    {
        _selectedBitmap = null;
        SelectedSnapshotImage.Source = null;
        EmptyPreviewPanel.Visibility = Visibility.Visible;
        EmptyPreviewTitle.Text = "No snapshot selected";
        EmptyPreviewMessage.Text = "Choose a saved capture from the list to preview it here.";
        SnapshotTitleTextBox.Text = string.Empty;
        SnapshotNotesTextBox.Text = string.Empty;
        SnapshotTagsTextBox.Text = string.Empty;
        FavoriteToggleLabel.Text = "Add Favorite";
        SetSelectionControlsEnabled(false);
    }

    private void SetSelectionControlsEnabled(bool enabled)
    {
        SnapshotDetailsPanel.IsEnabled = enabled;
        FavoriteToggleButton.IsEnabled = enabled;
        OpenSourceButton.IsEnabled = enabled &&
            SelectedItem is { } item &&
            !string.IsNullOrWhiteSpace(item.DocumentPath) &&
            File.Exists(item.DocumentPath);
        CopyButton.IsEnabled = enabled;
        SavePngButton.IsEnabled = enabled;
        SaveJpegButton.IsEnabled = enabled;
        DeleteButton.IsEnabled = enabled;
    }

    private void Close_Click(object sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);
}
