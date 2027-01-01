using Microsoft.Win32;
using PPS.PdfEngine;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace PPS.App;

/// <summary>
/// A non-destructive page organiser. Page edits are held as a page-order map
/// and rotation deltas until the user saves. Merged source PDFs are staged in
/// a per-window temporary folder and never replace the active document early.
/// </summary>
public partial class PdfPageOrganizerWindow : Window
{
    private readonly PdfPageOrganizerService _organizer = new();
    private readonly ObservableCollection<PageThumbnailItem> _pages = [];
    private readonly string _workingDirectory;
    private readonly SemaphoreSlim _thumbnailSemaphore = new(1, 1);

    private PdfDocumentSession? _previewSession;
    private string _documentPath;
    private string _workingBasePath;
    private string? _acceptedPassword;
    private bool _ownsWorkingBase;
    private bool _isDirty;
    private bool _isBusy;
    private bool _renderingVisibleThumbnails;
    private Point _dragStart;

    public string CurrentDocumentPath => _documentPath;

    public PdfPageOrganizerWindow(string pdfPath)
    {
        if (string.IsNullOrWhiteSpace(pdfPath))
            throw new ArgumentException("A PDF path is required.", nameof(pdfPath));

        InitializeComponent();

        _documentPath = Path.GetFullPath(pdfPath);
        _workingBasePath = _documentPath;
        _workingDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PPS",
            "PageOrganiser",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_workingDirectory);
        PageListBox.ItemsSource = _pages;
        DocumentPathText.Text = _documentPath;
        UpdatePageCount();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await LoadPreviewSessionAsync(resetPages: true);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Could not open PDF",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isBusy)
        {
            e.Cancel = true;
            return;
        }

        if (!_isDirty)
            return;

        var result = MessageBox.Show(this,
            "The page order, rotations or merged pages have not been saved. Close without saving these changes?",
            "Unsaved page changes",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
            e.Cancel = true;
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        DisposePreviewSession();

        try
        {
            if (Directory.Exists(_workingDirectory))
                Directory.Delete(_workingDirectory, recursive: true);
        }
        catch
        {
            // Temporary working files are best-effort cleanup.
        }

    }

    private async Task LoadPreviewSessionAsync(bool resetPages)
    {
        var path = _workingBasePath;
        var session = await Task.Run(() =>
        {
            // PdfDocumentSession requires a base render DPI of at least 96.
            // A 0.5 render zoom produces lightweight ~48-DPI thumbnail pixels.
            var preview = new PdfDocumentSession(path, RequestPdfPassword, renderDpi: 96);
            preview.SetZoom(0.5);
            return preview;
        });

        _previewSession = session;

        if (resetPages)
        {
            _pages.Clear();
            for (var pageNumber = 1; pageNumber <= session.PageCount; pageNumber++)
                _pages.Add(new PageThumbnailItem(pageNumber));
        }

        DocumentPathText.Text = _documentPath;
        UpdatePageLabels();
        UpdatePageCount();
        await Dispatcher.InvokeAsync(() =>
        {
            PageListBox.UpdateLayout();
            ThumbnailScrollViewer.UpdateLayout();
        });

        await RenderVisibleThumbnailsAsync();
    }

    private string? RequestPdfPassword(bool passwordWasRejected)
    {
        return Dispatcher.Invoke(() =>
        {
            if (passwordWasRejected)
                _acceptedPassword = null;
            else if (_acceptedPassword is not null)
                return _acceptedPassword;

            var dialog = new PdfPasswordDialog(passwordWasRejected)
            {
                Owner = this
            };

            if (dialog.ShowDialog() != true)
                return null;

            _acceptedPassword = dialog.Password;
            return dialog.Password;
        });
    }

    private void DisposePreviewSession()
    {
        var previous = _previewSession;
        _previewSession = null;
        previous?.Dispose();
    }

    private async void ThumbnailScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        await RenderVisibleThumbnailsAsync();
    }

    private async Task RenderVisibleThumbnailsAsync()
    {
        var session = _previewSession;
        if (_renderingVisibleThumbnails || session is null || _isBusy ||
            !IsLoaded || _pages.Count == 0)
        {
            return;
        }

        _renderingVisibleThumbnails = true;
        await Task.Yield();
        try
        {
            if (!ReferenceEquals(session, _previewSession) || _isBusy)
                return;

            PageListBox.UpdateLayout();
            var viewportHeight = ThumbnailScrollViewer.ViewportHeight;

            for (var index = 0; index < _pages.Count; index++)
            {
                var item = _pages[index];
                if (item.Thumbnail is not null || item.IsLoading)
                    continue;

                if (PageListBox.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
                    continue;

                Rect bounds;
                try
                {
                    var origin = container.TransformToAncestor(ThumbnailScrollViewer)
                        .Transform(new Point(0, 0));
                    bounds = new Rect(origin, container.RenderSize);
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                if (bounds.Bottom < 0 || bounds.Top > viewportHeight)
                    continue;

                _ = RenderThumbnailAsync(item, session);
            }
        }
        finally
        {
            _renderingVisibleThumbnails = false;
        }
    }

    private async Task RenderThumbnailAsync(PageThumbnailItem item, PdfDocumentSession session)
    {
        item.IsLoading = true;
        await _thumbnailSemaphore.WaitAsync();
        try
        {
            if (!ReferenceEquals(session, _previewSession))
                return;

            var rendered = await Task.Run(() => session.RenderPage(item.SourcePageNumber));
            var bitmap = BitmapSource.Create(
                rendered.PixelWidth,
                rendered.PixelHeight,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                rendered.BgraPixels,
                rendered.Stride);
            bitmap.Freeze();

            if (ReferenceEquals(session, _previewSession))
                item.Thumbnail = bitmap;
        }
        catch (ObjectDisposedException)
        {
            // The preview session was intentionally closed before a file operation.
        }
        catch (Exception exception)
        {
            item.PreviewError = exception.Message;
        }
        finally
        {
            item.IsLoading = false;
            _thumbnailSemaphore.Release();
        }
    }

    private void PageListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selectedCount = PageListBox.SelectedItems.Count;
        StatusText.Text = selectedCount == 0
            ? "Select one or more pages, or drag a page to reorder it."
            : $"{selectedCount} page(s) selected.";
    }

    private void SelectAllPages_Click(object sender, RoutedEventArgs e)
    {
        if (_pages.Count == 0)
        {
            StatusText.Text = "There are no pages to select.";
            return;
        }

        PageListBox.SelectAll();
        StatusText.Text = $"Selected all {_pages.Count} pages.";
    }

    private void DeselectAllPages_Click(object sender, RoutedEventArgs e)
    {
        PageListBox.UnselectAll();
        StatusText.Text = "Page selection cleared.";
    }

    private void GoToPage_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(GoToPageTextBox.Text?.Trim(), out var pageNumber))
        {
            StatusText.Text = "Enter a valid page number.";
            GoToPageTextBox.Focus();
            GoToPageTextBox.SelectAll();
            return;
        }

        if (pageNumber < 1 || pageNumber > _pages.Count)
        {
            StatusText.Text = $"Enter a page number between 1 and {_pages.Count}.";
            GoToPageTextBox.Focus();
            GoToPageTextBox.SelectAll();
            return;
        }

        var target = _pages[pageNumber - 1];
        PageListBox.SelectedItems.Clear();
        PageListBox.SelectedItem = target;
        PageListBox.ScrollIntoView(target);
        GoToPageTextBox.Text = pageNumber.ToString();
        StatusText.Text = $"Selected page {pageNumber} of {_pages.Count}.";
    }

    private void GoToPageTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        GoToPage_Click(sender, e);
    }

    private void PageListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(PageListBox);
    }

    private void PageListBox_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            PageListBox.SelectedItems.Count == 0)
        {
            return;
        }

        var current = e.GetPosition(PageListBox);
        if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var sourceItem = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (sourceItem?.DataContext is not PageThumbnailItem draggedItem)
            return;

        if (!PageListBox.SelectedItems.Contains(draggedItem))
        {
            PageListBox.SelectedItems.Clear();
            PageListBox.SelectedItem = draggedItem;
        }

        DragDrop.DoDragDrop(PageListBox, draggedItem, DragDropEffects.Move);
        _dragStart = current;
    }

    private void PageListBox_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(PageThumbnailItem)) is not PageThumbnailItem target ||
            !_pages.Contains(target))
        {
            return;
        }

        var moving = _pages
            .Where(item => PageListBox.SelectedItems.Contains(item))
            .ToList();

        if (moving.Count == 0 || moving.Contains(target))
            return;

        var insertIndex = _pages.IndexOf(target);
        var removedBeforeTarget = moving.Count(item => _pages.IndexOf(item) < insertIndex);

        foreach (var item in moving)
            _pages.Remove(item);

        insertIndex = Math.Max(0, insertIndex - removedBeforeTarget);
        foreach (var item in moving)
            _pages.Insert(insertIndex++, item);

        PageListBox.SelectedItems.Clear();
        foreach (var item in moving)
            PageListBox.SelectedItems.Add(item);

        _isDirty = true;
        UpdatePageLabels();
        UpdatePageCount();
        e.Handled = true;
        StatusText.Text = "Page order changed. Save to apply the new order.";
    }

    private void RotateLeft_Click(object sender, RoutedEventArgs e) =>
        RotateSelectedPages(270);

    private void RotateRight_Click(object sender, RoutedEventArgs e) =>
        RotateSelectedPages(90);

    private void RotateSelectedPages(int degrees)
    {
        var selected = GetSelectedPages();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select the pages you want to rotate.";
            return;
        }

        foreach (var page in selected)
            page.RotationDelta = (page.RotationDelta + degrees) % 360;

        _isDirty = true;
        StatusText.Text = $"Rotated {selected.Count} page(s). Save to apply the rotations.";
    }

    private void DuplicateSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedPages();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select the pages you want to duplicate.";
            return;
        }

        // Insert each copy immediately after its source. Work backwards so
        // earlier insertions do not invalidate the remaining source indices.
        var sourceIndices = selected.Select(_pages.IndexOf).ToArray();
        var duplicates = new List<PageThumbnailItem>(selected.Count);

        for (var index = selected.Count - 1; index >= 0; index--)
        {
            var source = selected[index];
            var duplicate = new PageThumbnailItem(source.SourcePageNumber)
            {
                RotationDelta = source.RotationDelta,
                Thumbnail = source.Thumbnail,
                PreviewError = source.PreviewError
            };

            _pages.Insert(sourceIndices[index] + 1, duplicate);
            duplicates.Add(duplicate);
        }

        duplicates.Reverse();
        PageListBox.SelectedItems.Clear();
        foreach (var duplicate in duplicates)
            PageListBox.SelectedItems.Add(duplicate);

        _isDirty = true;
        UpdatePageLabels();
        UpdatePageCount();
        PageListBox.ScrollIntoView(duplicates[0]);
        StatusText.Text = $"Duplicated {duplicates.Count} page(s). Save to apply.";
    }

    private void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedPages();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select the pages you want to delete.";
            return;
        }

        if (selected.Count >= _pages.Count)
        {
            MessageBox.Show(this, "A PDF must contain at least one page. Select fewer pages to delete.",
                "Cannot delete every page", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        foreach (var page in selected)
            _pages.Remove(page);

        _isDirty = true;
        UpdatePageLabels();
        UpdatePageCount();
        StatusText.Text = $"Deleted {selected.Count} page(s) from the working order. Save to apply.";
    }

    private async void MergePdf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Insert or merge one or more PDFs",
            Filter = "PDF documents (*.pdf)|*.pdf",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var sourcePaths = dialog.FileNames
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (sourcePaths.Length == 0)
            return;

        var activeDocumentPaths = new HashSet<string>(
            new[] { _workingBasePath, _documentPath }
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(Path.GetFullPath),
            StringComparer.OrdinalIgnoreCase);

        var activeDocumentSelection = sourcePaths.FirstOrDefault(activeDocumentPaths.Contains);
        if (activeDocumentSelection is not null)
        {
            MessageBox.Show(this,
                $"The active document cannot be selected as an input PDF:\n{Path.GetFileName(activeDocumentSelection)}",
                "Active document selected",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var selectedPages = GetSelectedPages();
        var insertionIndex = selectedPages.Count > 0
            ? _pages.IndexOf(selectedPages[0])
            : _pages.Count;
        var existingPageCount = _previewSession?.PageCount ?? 0;
        var previousWorkingPath = _workingBasePath;
        var previousWasOwned = _ownsWorkingBase;
        var mergedPath = Path.Combine(_workingDirectory, $"merged-{Guid.NewGuid():N}.pdf");
        var inputPaths = new[] { _workingBasePath }.Concat(sourcePaths).ToArray();

        SetBusy(true, $"Merging {sourcePaths.Length} PDF file(s) into the working copy...");
        DisposePreviewSession();

        try
        {
            var passwords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_acceptedPassword is not null)
                passwords[Path.GetFullPath(_workingBasePath)] = _acceptedPassword;

            // Continue prompting when more than one selected PDF is password-protected.
            // Each accepted password is retained for the next merge attempt.
            while (true)
            {
                try
                {
                    await _organizer.MergeAsync(
                        inputPaths,
                        mergedPath,
                        inputPasswords: passwords);
                    break;
                }
                catch (PdfPageOrganizerPasswordException passwordException)
                {
                    var suppliedPassword = RequestPasswordForFile(passwordException.PdfPath);
                    if (suppliedPassword is null)
                        throw new OperationCanceledException(
                            "PDF merge was cancelled because a password was not supplied.");

                    passwords[Path.GetFullPath(passwordException.PdfPath)] = suppliedPassword;
                }
            }

            _workingBasePath = mergedPath;
            _ownsWorkingBase = true;
            _acceptedPassword = null;
            await LoadPreviewSessionAsync(resetPages: false);

            var totalPageCount = _previewSession?.PageCount ?? 0;
            var addedPages = totalPageCount - existingPageCount;
            if (addedPages <= 0)
                throw new InvalidDataException("The selected PDF files did not contain any pages to insert.");

            for (var pageNumber = existingPageCount + 1; pageNumber <= totalPageCount; pageNumber++)
                _pages.Insert(insertionIndex++, new PageThumbnailItem(pageNumber));

            if (previousWasOwned && File.Exists(previousWorkingPath))
                File.Delete(previousWorkingPath);

            _isDirty = true;
            UpdatePageLabels();
            UpdatePageCount();

            var sourceDescription = sourcePaths.Length == 1
                ? Path.GetFileName(sourcePaths[0])
                : $"{sourcePaths.Length} PDF files";
            StatusText.Text = $"Inserted {addedPages} page(s) from {sourceDescription}. Save to apply.";
        }
        catch (Exception exception)
        {
            // A preview session may already have been opened on the merged temp file.
            // Dispose it before deleting that file or restoring the previous working copy.
            DisposePreviewSession();
            if (File.Exists(mergedPath))
                File.Delete(mergedPath);

            if (exception is OperationCanceledException)
            {
                StatusText.Text = "Merge cancelled. The working PDF has not been changed.";
            }
            else
            {
                MessageBox.Show(this, exception.Message, "Could not merge PDFs",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }

            if (_previewSession is null && File.Exists(previousWorkingPath))
            {
                _workingBasePath = previousWorkingPath;
                _ownsWorkingBase = previousWasOwned;
                await LoadPreviewSessionAsync(resetPages: false);
            }
        }
        finally
        {
            SetBusy(false, StatusText.Text);
        }
    }

    private string? RequestPasswordForFile(string path)
    {
        return Dispatcher.Invoke(() =>
        {
            var dialog = new PdfPasswordDialog(false) { Owner = this };
            if (dialog.ShowDialog() != true)
                return null;

            return dialog.Password;
        });
    }

    private async void ExtractSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedPages();
        if (selected.Count == 0)
        {
            StatusText.Text = "Select the pages you want to extract.";
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Extract selected PDF pages",
            FileName = Path.GetFileNameWithoutExtension(_documentPath) + "-extracted.pdf",
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        SetBusy(true, "Extracting selected pages...");
        string? materializedPath = null;
        try
        {
            materializedPath = await MaterializeCurrentOrderAsync();
            var selectedNumbers = selected.Select(item => _pages.IndexOf(item) + 1).ToArray();
            await _organizer.ExtractPagesAsync(materializedPath, selectedNumbers, dialog.FileName);
            StatusText.Text = $"Extracted {selected.Count} page(s) to {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Could not extract pages",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (materializedPath is not null && File.Exists(materializedPath))
                File.Delete(materializedPath);
            SetBusy(false, StatusText.Text);
        }
    }

    private async void SplitRanges_Click(object sender, RoutedEventArgs e)
    {
        var expression = RangeExpressionTextBox.Text;
        if (string.IsNullOrWhiteSpace(expression))
        {
            StatusText.Text = "Enter one or more page ranges.";
            return;
        }

        var folderDialog = new OpenFolderDialog
        {
            Title = "Choose the folder for split PDFs",
            Multiselect = false
        };
        if (folderDialog.ShowDialog(this) != true)
            return;

        SetBusy(true, "Splitting the current page order into separate PDFs...");
        string? materializedPath = null;
        try
        {
            materializedPath = await MaterializeCurrentOrderAsync();
            await _organizer.SplitByRangesAsync(materializedPath, expression, folderDialog.FolderName);
            StatusText.Text = $"Split PDFs saved to {folderDialog.FolderName}.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "Could not split PDF",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (materializedPath is not null && File.Exists(materializedPath))
                File.Delete(materializedPath);
            SetBusy(false, StatusText.Text);
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) =>
        await SaveToPathAsync(_documentPath, savingAs: false);

    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save organised PDF as",
            FileName = Path.GetFileName(_documentPath),
            InitialDirectory = Path.GetDirectoryName(_documentPath),
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
            CheckPathExists = true
        };
        if (dialog.ShowDialog(this) == true)
            await SaveToPathAsync(dialog.FileName, savingAs: true);
    }

    private async Task SaveToPathAsync(string destinationPath, bool savingAs)
    {
        if (_pages.Count == 0)
            return;

        if (!_isDirty && !savingAs)
        {
            StatusText.Text = "There are no page changes to save.";
            return;
        }

        if (!savingAs && !StudioDialogService.Confirm(
                this,
                "Save page changes",
                "This rewrites the PDF page structure. Existing digital signatures may become invalid. Continue?",
                "Save PDF",
                "Cancel"))
        {
            return;
        }

        var destination = Path.GetFullPath(destinationPath);
        var previousWorkingPath = _workingBasePath;
        var previousWasOwned = _ownsWorkingBase;
        var orderedPath = Path.Combine(_workingDirectory, $"ordered-{Guid.NewGuid():N}.pdf");
        var rotations = _pages
            .Select((page, index) => new { Page = index + 1, page.RotationDelta })
            .Where(item => item.RotationDelta != 0)
            .ToDictionary(item => item.Page, item => item.RotationDelta);

        SetBusy(true, savingAs ? "Saving the organised PDF copy..." : "Saving page changes...");
        DisposePreviewSession();

        try
        {
            var pageOrder = _pages.Select(page => page.SourcePageNumber).ToArray();
            await _organizer.ReorderAndDeleteAsync(
                previousWorkingPath,
                pageOrder,
                orderedPath,
                _acceptedPassword);

            await _organizer.RotatePagesAsync(orderedPath, rotations, destination);

            _documentPath = destination;
            _workingBasePath = destination;
            _ownsWorkingBase = false;
            _acceptedPassword = null;
            _isDirty = false;

            if (previousWasOwned && !string.Equals(previousWorkingPath, destination, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(previousWorkingPath))
            {
                File.Delete(previousWorkingPath);
            }

            await LoadPreviewSessionAsync(resetPages: true);
            StatusText.Text = savingAs
                ? $"Saved organised copy · {Path.GetFileName(destination)}"
                : $"Saved page changes · {Path.GetFileName(destination)}";
        }
        catch (Exception exception)
        {
            MessageBox.Show(this,
                "The original PDF was kept where possible.\n\n" + exception.Message,
                "Could not save page changes",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            if (_previewSession is null && File.Exists(previousWorkingPath))
            {
                _workingBasePath = previousWorkingPath;
                _ownsWorkingBase = previousWasOwned;
                await LoadPreviewSessionAsync(resetPages: false);
            }
        }
        finally
        {
            if (File.Exists(orderedPath))
                File.Delete(orderedPath);
            SetBusy(false, StatusText.Text);
        }
    }

    private async Task<string> MaterializeCurrentOrderAsync()
    {
        var outputPath = Path.Combine(_workingDirectory, $"materialized-{Guid.NewGuid():N}.pdf");
        var orderedPath = Path.Combine(_workingDirectory, $"ordered-{Guid.NewGuid():N}.pdf");
        DisposePreviewSession();
        try
        {
            var pageOrder = _pages.Select(page => page.SourcePageNumber).ToArray();
            await _organizer.ReorderAndDeleteAsync(
                _workingBasePath,
                pageOrder,
                orderedPath,
                _acceptedPassword);

            var rotations = _pages
                .Select((page, index) => new { Page = index + 1, page.RotationDelta })
                .Where(item => item.RotationDelta != 0)
                .ToDictionary(item => item.Page, item => item.RotationDelta);
            await _organizer.RotatePagesAsync(orderedPath, rotations, outputPath);

            return outputPath;
        }
        finally
        {
            if (File.Exists(orderedPath))
                File.Delete(orderedPath);

            if (_previewSession is null && File.Exists(_workingBasePath))
                await LoadPreviewSessionAsync(resetPages: false);
        }
    }

    private List<PageThumbnailItem> GetSelectedPages() =>
        _pages.Where(item => PageListBox.SelectedItems.Contains(item)).ToList();

    private void UpdatePageLabels()
    {
        for (var index = 0; index < _pages.Count; index++)
            _pages[index].DisplayNumber = index + 1;
    }

    private void UpdatePageCount() =>
        PageCountText.Text = _pages.Count == 1 ? "1 page" : $"{_pages.Count} pages";

    private void SetBusy(bool busy, string status)
    {
        _isBusy = busy;
        OrganizerRootGrid.IsEnabled = !busy;
        PageListBox.IsEnabled = !busy;
        StatusText.Text = status;
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;

        if (!busy)
            _ = RenderVisibleThumbnailsAsync();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private static T? FindAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
                return match;

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private sealed class PageThumbnailItem : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        private string? _previewError;
        private bool _isLoading;
        private int _displayNumber;
        private int _rotationDelta;

        public int SourcePageNumber { get; }
        public int DisplayNumber
        {
            get => _displayNumber;
            set
            {
                if (_displayNumber == value) return;
                _displayNumber = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayLabel));
            }
        }

        public string DisplayLabel => $"Page {DisplayNumber}";

        public int RotationDelta
        {
            get => _rotationDelta;
            set
            {
                var normalized = (value % 360 + 360) % 360;
                if (_rotationDelta == normalized) return;
                _rotationDelta = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RotationAngle));
                OnPropertyChanged(nameof(RotationLabel));
            }
        }

        public int RotationAngle => RotationDelta;
        public string RotationLabel => RotationDelta == 0 ? string.Empty : $"{RotationDelta}°";

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (ReferenceEquals(_thumbnail, value)) return;
                _thumbnail = value;
                OnPropertyChanged();
            }
        }

        public string? PreviewError
        {
            get => _previewError;
            set
            {
                if (_previewError == value) return;
                _previewError = value;
                OnPropertyChanged();
            }
        }

        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                if (_isLoading == value) return;
                _isLoading = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public PageThumbnailItem(int sourcePageNumber)
        {
            SourcePageNumber = sourcePageNumber;
            DisplayNumber = sourcePageNumber;
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
