using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;
using PPS.PdfEngine;
using PPS.App.Services;
using PPS.App.Themes;
using System.Printing;
using System.Windows.Xps;

namespace PPS.App;

public partial class PdfDocumentView
{
    private readonly WindowsOcrService _windowsOcrService = new();
    private readonly HashSet<int> _dismissedScannedBannerPages = [];
    private int _scannedBannerCheckGeneration;
    private int _lastScannedBannerPage;

    private void InitializeSelectionActionPopup()
    {
        _selectionActionItemsPanel = new StackPanel
        {
            Margin = new Thickness(9),
            Width = 226
        };
        _selectionActionPopupTitle = new TextBlock
        {
            Text = "PDF SELECTION",
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 0, 2, 7)
        };
        _selectionActionPopupTitle.SetResourceReference(
            TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var content = new StackPanel();
        content.Children.Add(_selectionActionPopupTitle);
        var divider = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 0, 0, 6)
        };
        divider.SetResourceReference(Border.BackgroundProperty, "FloatingGlassBorderBrush");
        content.Children.Add(divider);
        content.Children.Add(_selectionActionItemsPanel);

        var chrome = new Border
        {
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(1),
            Child = content
        };
        chrome.SetResourceReference(Border.BackgroundProperty, "FloatingGlassBgBrush");
        chrome.SetResourceReference(Border.BorderBrushProperty, "FloatingGlassBorderBrush");
        chrome.SetResourceReference(Border.EffectProperty, "PdfPageShadowEffect");

        _selectionActionPopup = new Popup
        {
            Placement = PlacementMode.RelativePoint,
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.Fade,
            Child = chrome
        };
    }


    private void AddSelectionActionPopupItem(string label, Action action, bool enabled = true)
    {
        if (_selectionActionItemsPanel == null)
            return;

        var button = new Button
        {
            Content = label,
            Height = 30,
            Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(9, 3, 9, 3),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 11,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            IsEnabled = enabled,
            Cursor = Cursors.Hand
        };
        button.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        button.Click += (_, _) => action();
        _selectionActionItemsPanel.Children.Add(button);
    }


    private void CloseSelectionActionPopup()
    {
        if (_selectionActionPopup?.IsOpen == true)
            _selectionActionPopup.IsOpen = false;
    }


    private void ShowSelectionActionPopup(
        Canvas canvas,
        Rect selectionBounds,
        bool boxSelection)
    {
        if (_selectionActionPopup == null || _selectionActionItemsPanel == null ||
            !ReferenceEquals(canvas, _selectedPdfTextCanvas))
            return;

        _selectionActionItemsPanel.Children.Clear();
        _selectionActionPopupTitle!.Text = boxSelection
            ? "BOX / SNAPSHOT SELECTION"
            : "TEXT SELECTION";

        var hasText = !string.IsNullOrWhiteSpace(_selectedPdfText) &&
                      _selectedPdfCharacters.Count > 0;

        AddSelectionActionPopupItem("Copy selected text", CopySelectedPdfText, hasText);
        AddSelectionActionPopupItem(
            "Highlight selected text",
            () => ApplySelectedTextMarkup(TextMarkupAction.Highlight),
            hasText);
        AddSelectionActionPopupItem(
            "Underline selected text",
            () => ApplySelectedTextMarkup(TextMarkupAction.Underline),
            hasText);
        AddSelectionActionPopupItem(
            "Strikethrough selected text",
            () => ApplySelectedTextMarkup(TextMarkupAction.Strikethrough),
            hasText);

        if (boxSelection && _selectedBoxRegion.HasValue)
        {
            AddSelectionActionPopupItem(
                "Preview selected area snapshot…",
                PreviewSelectedBoxSnapshot);
            AddSelectionActionPopupItem(
                "Copy selected area as image",
                CopySelectedBoxAsImage);
            AddSelectionActionPopupItem(
                "Save selected area as PNG…",
                SaveSelectedBoxAsPng);
            AddSelectionActionPopupItem(
                "Recognize text in selected area (Offline OCR)",
                RunSelectedBoxOcr);
        }
        else if (hasText)
        {
            AddSelectionActionPopupItem(
                "Preview selected text snapshot…",
                PreviewSelectedTextSnapshot);
            AddSelectionActionPopupItem(
                "Copy selected text as cropped image",
                CopySelectedTextAsImage);
            AddSelectionActionPopupItem(
                "Save selected text as PNG…",
                SaveSelectedTextAsPng);
        }

        AddSelectionActionPopupItem(
            "Find selected text in PDF",
            FindSelectedPdfText,
            hasText);
        AddSelectionActionPopupItem("Clear selection", ClearPdfTextSelection);

        _selectionActionPopup.PlacementTarget = canvas;
        var popupWidth = 244.0;
        var popupHeight = _selectionActionItemsPanel.Children.Count * 32.0 + 42.0;
        var x = Math.Clamp(selectionBounds.Left, 8, Math.Max(8, canvas.ActualWidth - popupWidth - 8));
        var y = selectionBounds.Bottom + 8;
        if (y + popupHeight > canvas.ActualHeight)
            y = Math.Max(8, selectionBounds.Top - popupHeight - 8);

        _selectionActionPopup.HorizontalOffset = x;
        _selectionActionPopup.VerticalOffset = y;
        _selectionActionPopup.IsOpen = true;
    }


    private void CopySelectedPdfText()
    {
        if (string.IsNullOrWhiteSpace(_selectedPdfText))
            return;

        try
        {
            Clipboard.SetText(_selectedPdfText);
            ReaderStatusText.Text = $"Copied {_selectedPdfText.Length:N0} selected PDF text characters.";
            CloseSelectionActionPopup();
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not copy selected text: {ex.Message}";
        }
    }


    private void FindSelectedPdfText()
    {
        if (string.IsNullOrWhiteSpace(_selectedPdfText))
            return;

        var query = _selectedPdfText.Trim();
        CloseSelectionActionPopup();
        FocusSearch();
        SearchTextBox.Text = query;
    }


    private void RunSelectedBoxOcr()
    {
        if (!_selectedBoxRegion.HasValue || _selectedPdfTextPageNumber < 1)
            return;

        var pageNumber = _selectedPdfTextPageNumber;
        var region = _selectedBoxRegion.Value;
        CloseSelectionActionPopup();
        _ = ExtractSelectedAreaAsync(pageNumber, region);
    }


    private void PreviewSelectedTextSnapshot() =>
        _ = PreviewSelectedTextSnapshotAsync();

    private async Task PreviewSelectedTextSnapshotAsync()
    {
        if (_selectedPdfCharacters.Count == 0 || _selectedPdfTextPageNumber < 1 ||
            _selectedPdfTextCanvas == null)
            return;

        var pageNumber = _selectedPdfTextPageNumber;
        var region = AddSnapshotPadding(GetSelectedPdfTextBounds(), _selectedPdfTextCanvas);
        CloseSelectionActionPopup();

        try
        {
            var snapshot = await CreateSelectedRegionSnapshotAsync(pageNumber, region);
            ShowSnapshotPreview(snapshot, pageNumber, "Text selection");
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not prepare snapshot preview: {ex.Message}";
        }
    }

    private void PreviewSelectedBoxSnapshot() =>
        _ = PreviewSelectedBoxSnapshotAsync();

    private async Task PreviewSelectedBoxSnapshotAsync()
    {
        if (!_selectedBoxRegion.HasValue || _selectedPdfTextPageNumber < 1)
            return;

        var pageNumber = _selectedPdfTextPageNumber;
        var region = _selectedBoxRegion.Value;
        CloseSelectionActionPopup();

        try
        {
            var snapshot = await CreateSelectedRegionSnapshotAsync(pageNumber, region);
            ShowSnapshotPreview(snapshot, pageNumber, "Area selection");
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not prepare snapshot preview: {ex.Message}";
        }
    }

    private void SnapshotLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (SnapshotLibraryPanel.Visibility == Visibility.Visible)
        {
            SetSnapshotLibraryPanelVisible(false);
            return;
        }

        CloseSelectionActionPopup();
        if (TextExtractionPanel.Visibility == Visibility.Visible)
            CloseTextExtractionPanel_Click(this, new RoutedEventArgs());
        if (SearchPanel.Visibility == Visibility.Visible)
            CloseSearchPanel();

        SnapshotLibraryPanel.RefreshLibrary();
        SetSnapshotLibraryPanelVisible(true);
        ReaderStatusText.Text = "Snapshot Library opened · Local captures";
    }

    private void SnapshotLibraryPanel_CloseRequested(object? sender, EventArgs e) =>
        SetSnapshotLibraryPanelVisible(false);

    private void SnapshotLibraryPanel_OpenSourceRequested(string documentPath, int pageNumber)
    {
        SetSnapshotLibraryPanelVisible(false);
        SnapshotSourceRequested?.Invoke(documentPath, pageNumber);
    }

    private void ShowSnapshotPreview(BitmapSource snapshot, int pageNumber, string selectionKind)
    {
        var preview = new PdfSnapshotPreviewWindow(snapshot, pageNumber, selectionKind, FilePath);
        var owner = Window.GetWindow(this);
        if (owner != null)
            preview.Owner = owner;

        preview.ShowDialog();
        ReaderStatusText.Text = $"Snapshot preview closed · Page {pageNumber} · {selectionKind}";
    }

    private void CopySelectedTextAsImage() =>
        _ = CopySelectedTextAsImageAsync();

    private async Task CopySelectedTextAsImageAsync()
    {
        if (_selectedPdfCharacters.Count == 0 || _selectedPdfTextPageNumber < 1 ||
            _selectedPdfTextCanvas == null)
            return;

        var pageNumber = _selectedPdfTextPageNumber;
        var region = AddSnapshotPadding(GetSelectedPdfTextBounds(), _selectedPdfTextCanvas);
        CloseSelectionActionPopup();

        try
        {
            var snapshot = await CreateSelectedRegionSnapshotAsync(pageNumber, region);
            Clipboard.SetImage(snapshot);
            ReaderStatusText.Text =
                $"Copied selected PDF text as a cropped image · {snapshot.PixelWidth:N0} × {snapshot.PixelHeight:N0} px · 300 DPI";
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not copy selected PDF text as an image: {ex.Message}";
        }
    }

    private void SaveSelectedTextAsPng() =>
        _ = SaveSelectedTextAsPngAsync();

    private async Task SaveSelectedTextAsPngAsync()
    {
        if (_selectedPdfCharacters.Count == 0 || _selectedPdfTextPageNumber < 1 ||
            _selectedPdfTextCanvas == null)
            return;

        var pageNumber = _selectedPdfTextPageNumber;
        var region = AddSnapshotPadding(GetSelectedPdfTextBounds(), _selectedPdfTextCanvas);
        var dialog = CreateSelectionSnapshotSaveDialog(pageNumber, "Text");
        if (!ShowSelectionSnapshotSaveDialog(dialog))
            return;

        CloseSelectionActionPopup();

        try
        {
            await SaveSelectionSnapshotAsync(pageNumber, region, dialog.FileName);
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not save selected PDF text as an image: {ex.Message}";
        }
    }

    private static Rect AddSnapshotPadding(Rect bounds, Canvas canvas)
    {
        if (bounds.IsEmpty)
            return bounds;

        const double padding = 3.0;
        var left = Math.Max(0, bounds.Left - padding);
        var top = Math.Max(0, bounds.Top - padding);
        var right = Math.Min(canvas.ActualWidth, bounds.Right + padding);
        var bottom = Math.Min(canvas.ActualHeight, bounds.Bottom + padding);
        return new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    private Microsoft.Win32.SaveFileDialog CreateSelectionSnapshotSaveDialog(
        int pageNumber,
        string selectionKind) =>
        new()
        {
            Title = $"Save selected PDF {selectionKind.ToLowerInvariant()} as an image",
            Filter = "PNG image (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"PPS-Page-{pageNumber}-{selectionKind}-Snapshot.png",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };

    private bool ShowSelectionSnapshotSaveDialog(Microsoft.Win32.SaveFileDialog dialog)
    {
        var owner = Window.GetWindow(this);
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true;
    }

    private async Task SaveSelectionSnapshotAsync(int pageNumber, Rect region, string filePath)
    {
        var snapshot = await CreateSelectedRegionSnapshotAsync(pageNumber, region);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(snapshot));

        using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(stream);

        ReaderStatusText.Text =
            $"Saved selected PDF region · {Path.GetFileName(filePath)} · {snapshot.PixelWidth:N0} × {snapshot.PixelHeight:N0} px";
    }

    private void CopySelectedBoxAsImage() =>
        _ = CopySelectedBoxAsImageAsync();

    private async Task CopySelectedBoxAsImageAsync()
    {
        if (!_selectedBoxRegion.HasValue || _selectedPdfTextPageNumber < 1)
            return;

        var pageNumber = _selectedPdfTextPageNumber;
        var region = _selectedBoxRegion.Value;
        CloseSelectionActionPopup();

        try
        {
            var snapshot = await CreateSelectedRegionSnapshotAsync(pageNumber, region);
            Clipboard.SetImage(snapshot);
            ReaderStatusText.Text =
                $"Copied selected PDF area as an image · {snapshot.PixelWidth:N0} × {snapshot.PixelHeight:N0} px · 300 DPI";
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not copy selected PDF area as an image: {ex.Message}";
        }
    }

    private void SaveSelectedBoxAsPng() =>
        _ = SaveSelectedBoxAsPngAsync();

    private async Task SaveSelectedBoxAsPngAsync()
    {
        if (!_selectedBoxRegion.HasValue || _selectedPdfTextPageNumber < 1)
            return;

        var pageNumber = _selectedPdfTextPageNumber;
        var region = _selectedBoxRegion.Value;
        var dialog = CreateSelectionSnapshotSaveDialog(pageNumber, "Area");
        if (!ShowSelectionSnapshotSaveDialog(dialog))
            return;

        CloseSelectionActionPopup();

        try
        {
            await SaveSelectionSnapshotAsync(pageNumber, region, dialog.FileName);
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not save selected PDF area: {ex.Message}";
        }
    }

    /// <summary>
    /// Renders a selected page rectangle at 300 DPI and returns an image containing
    /// only that rectangle. The source PDF is never modified.
    /// </summary>
    private async Task<BitmapSource> CreateSelectedRegionSnapshotAsync(int pageNumber, Rect selectedRegion)
    {
        if (pageNumber < 1 || pageNumber > (_session?.PageCount ?? 0))
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (selectedRegion.Width < 4 || selectedRegion.Height < 4)
            throw new InvalidOperationException("Select a larger area of the PDF page.");

        // Crop the exact raster currently displayed by the reader. Re-rendering
        // the PDF at a second zoom introduced a coordinate mismatch between the
        // WPF selection canvas and PDFium's new page bitmap.
        if (!_realizedPageViewports.TryGetValue(pageNumber, out var viewport) ||
            viewport.RenderedPage is not { } rendered)
        {
            throw new InvalidOperationException(
                "The selected PDF page is no longer available. Select the area again.");
        }

        var selectionCanvas = viewport.SelectionLayer;
        var canvasWidth = selectionCanvas.ActualWidth;
        var canvasHeight = selectionCanvas.ActualHeight;
        if (canvasWidth <= 0 || canvasHeight <= 0)
            throw new InvalidOperationException("The selected PDF page has no valid layout size.");

        var pixelScaleX = rendered.PixelWidth / canvasWidth;
        var pixelScaleY = rendered.PixelHeight / canvasHeight;
        if (!double.IsFinite(pixelScaleX) || !double.IsFinite(pixelScaleY) ||
            pixelScaleX <= 0 || pixelScaleY <= 0)
        {
            throw new InvalidOperationException("The selected PDF page has invalid raster scaling.");
        }

        var left = Math.Clamp(
            (int)Math.Floor(selectedRegion.Left * pixelScaleX),
            0,
            rendered.PixelWidth - 1);
        var top = Math.Clamp(
            (int)Math.Floor(selectedRegion.Top * pixelScaleY),
            0,
            rendered.PixelHeight - 1);
        var right = Math.Clamp(
            (int)Math.Ceiling(selectedRegion.Right * pixelScaleX),
            left + 1,
            rendered.PixelWidth);
        var bottom = Math.Clamp(
            (int)Math.Ceiling(selectedRegion.Bottom * pixelScaleY),
            top + 1,
            rendered.PixelHeight);

        var cropWidth = right - left;
        var cropHeight = bottom - top;
        var cropStride = checked(cropWidth * 4);
        var cropPixels = await Task.Run(() =>
        {
            if (rendered.Stride < checked(rendered.PixelWidth * 4) ||
                rendered.BgraPixels.Length < checked(rendered.Stride * rendered.PixelHeight))
            {
                throw new InvalidDataException("The displayed PDF page has an invalid pixel buffer.");
            }

            var pixels = new byte[checked(cropStride * cropHeight)];
            for (var row = 0; row < cropHeight; row++)
            {
                var sourceOffset = checked((top + row) * rendered.Stride + left * 4);
                var targetOffset = checked(row * cropStride);
                Buffer.BlockCopy(
                    rendered.BgraPixels,
                    sourceOffset,
                    pixels,
                    targetOffset,
                    cropStride);
            }

            return pixels;
        });

        // Preserve the displayed raster's real pixel density when creating the
        // crop, then resample it onto an opaque white 300-DPI image. This keeps
        // the crop aligned with the visible selection while providing a
        // consistent, self-contained clipboard/PNG result.
        var sourceDpiX = 96.0 * pixelScaleX;
        var sourceDpiY = 96.0 * pixelScaleY;
        var sourceBitmap = BitmapSource.Create(
            cropWidth,
            cropHeight,
            sourceDpiX,
            sourceDpiY,
            PixelFormats.Bgra32,
            null,
            cropPixels,
            cropStride);
        sourceBitmap.Freeze();

        const double snapshotDpi = 300.0;
        var targetWidth = Math.Max(1, (int)Math.Ceiling(selectedRegion.Width * snapshotDpi / 96.0));
        var targetHeight = Math.Max(1, (int)Math.Ceiling(selectedRegion.Height * snapshotDpi / 96.0));
        var targetDipWidth = targetWidth * 96.0 / snapshotDpi;
        var targetDipHeight = targetHeight * 96.0 / snapshotDpi;

        var flattenedBitmap = new RenderTargetBitmap(
            targetWidth,
            targetHeight,
            snapshotDpi,
            snapshotDpi,
            PixelFormats.Pbgra32);

        var visual = new DrawingVisual();
        using (var drawingContext = visual.RenderOpen())
        {
            var targetBounds = new Rect(0, 0, targetDipWidth, targetDipHeight);
            drawingContext.DrawRectangle(Brushes.White, null, targetBounds);
            drawingContext.DrawImage(sourceBitmap, targetBounds);
        }

        flattenedBitmap.Render(visual);
        flattenedBitmap.Freeze();
        return flattenedBitmap;
    }


    private void ApplySelectedTextMarkup(TextMarkupAction action)
    {
        if (_session == null || _selectedPdfTextPageNumber < 1 ||
            _selectedPdfCharacters.Count == 0)
            return;

        var pointScale = 72.0 / (96.0 * _session.Zoom);
        var additions = new List<PdfMarkup>();

        foreach (var line in GroupSelectedTextByLine(_selectedPdfCharacters))
        {
            if (line.Count == 0)
                continue;

            var left = line.Min(character => character.Left);
            var top = line.Min(character => character.Top);
            var right = line.Max(character => character.Right);
            var bottom = line.Max(character => character.Bottom);
            var width = right - left;
            var height = bottom - top;

            if (width < 1 || height < 1)
                continue;

            if (action == TextMarkupAction.Highlight)
            {
                var alpha = (byte)Math.Clamp(
                    (int)Math.Round(_highlightOpacityPercent * 255.0 / 100.0),
                    0, 255);
                additions.Add(new PdfMarkup(
                    _selectedPdfTextPageNumber,
                    PdfMarkupKind.Highlight,
                    left * pointScale,
                    top * pointScale,
                    width * pointScale,
                    height * pointScale,
                    Array.Empty<PdfMarkupPoint>())
                {
                    FillArgb = ToArgb(_highlightColor, alpha)
                });
                continue;
            }

            var lineY = action == TextMarkupAction.Underline
                ? bottom - Math.Max(0.5, height * 0.06)
                : top + height * 0.52;
            var penWidth = Math.Clamp(Math.Min(PenWidthSlider.Value, 1.8), 0.5, 1.8);
            var points = new[]
            {
                new PdfMarkupPoint(left * pointScale, lineY * pointScale),
                new PdfMarkupPoint(right * pointScale, lineY * pointScale)
            };

            additions.Add(new PdfMarkup(
                _selectedPdfTextPageNumber,
                PdfMarkupKind.Pen,
                left * pointScale,
                lineY * pointScale,
                width * pointScale,
                0,
                points)
            {
                BorderArgb = ToArgb(_penColor),
                PenWidth = penWidth
            });
        }

        if (additions.Count == 0)
            return;

        _markupHistory.RecordBeforeChange(CloneMarkups());
        _markups.AddRange(additions);
        _selectedMarkupIndex = -1;
        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
        MarkDocumentDirty();
        UpdateActionButtons();
        CloseSelectionActionPopup();

        ReaderStatusText.Text = action switch
        {
            TextMarkupAction.Highlight => "Selected PDF text highlighted · Save to commit",
            TextMarkupAction.Underline => "Selected PDF text underlined · Save to commit",
            TextMarkupAction.Strikethrough => "Selected PDF text struck through · Save to commit",
            _ => "Text annotation applied · Save to commit"
        };
    }


    private static IReadOnlyList<List<PdfTextCharacter>> GroupSelectedTextByLine(
        IReadOnlyList<PdfTextCharacter> characters)
    {
        var lines = new List<List<PdfTextCharacter>>();
        foreach (var character in characters.OrderBy(item => item.Top).ThenBy(item => item.Left))
        {
            var height = Math.Max(1, character.Bottom - character.Top);
            var tolerance = Math.Max(3, height * 0.30);
            var matchingLine = lines
                .Select((line, index) => new
                {
                    Index = index,
                    Baseline = line.Average(item => item.Bottom),
                    Height = line.Average(item => Math.Max(1, item.Bottom - item.Top))
                })
                .Where(line => Math.Abs(line.Baseline - character.Bottom) <=
                               Math.Max(tolerance, line.Height * 0.30))
                .OrderBy(line => Math.Abs(line.Baseline - character.Bottom))
                .FirstOrDefault();

            if (matchingLine == null)
                lines.Add([character]);
            else
                lines[matchingLine.Index].Add(character);
        }

        return lines
            .Select(line => line.OrderBy(character => character.Left).ToList())
            .OrderBy(line => line.Min(character => character.Top))
            .ToArray();
    }


    public void FocusSearch()
    {
        if (_session == null || _isDisposed)
            return;

        CloseSelectionActionPopup();
        SetSnapshotLibraryPanelVisible(false);
        SetTextExtractionPanelVisible(false);
        SearchPanel.Visibility = Visibility.Visible;
        SearchTextBox.Focus();
        SearchTextBox.SelectAll();
    }


    private void SearchButton_Click(object sender, RoutedEventArgs e) => FocusSearch();


    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressSearchTextChanged)
            _ = RunDocumentSearchAsync(SearchTextBox.Text);
    }


    private async Task RunDocumentSearchAsync(string query)
    {
        _searchCancellation?.Cancel();
        _searchCancellation = null;
        var runId = Interlocked.Increment(ref _searchRunId);

        if (string.IsNullOrWhiteSpace(query) || _session == null)
        {
            _searchMatches.Clear();
            _activeSearchMatchIndex = -1;
            SearchMatchCountText.Text = "0 of 0";
            RefreshSearchHighlights();
            return;
        }

        var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        SearchMatchCountText.Text = "Searching…";

        try
        {
            // Avoid scanning the full document on every keystroke.
            await Task.Delay(140, cancellation.Token);
            var session = _session;
            if (session == null)
                return;

            var matches = await Task.Run(
                () => session.SearchText(query, cancellation.Token),
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            if (runId != Volatile.Read(ref _searchRunId) ||
                !ReferenceEquals(session, _session))
                return;

            _searchMatches.Clear();
            _searchMatches.AddRange(matches);
            _activeSearchMatchIndex = _searchMatches.Count > 0 ? 0 : -1;
            UpdateSearchMatchCounter();
            RefreshSearchHighlights();

            if (_activeSearchMatchIndex >= 0)
                await NavigateToSearchMatchAsync(_activeSearchMatchIndex);
        }
        catch (OperationCanceledException)
        {
            // A newer query or a closed search panel replaced this request.
        }
        catch (Exception ex)
        {
            if (runId == Volatile.Read(ref _searchRunId))
            {
                SearchMatchCountText.Text = "Search error";
                ReaderStatusText.Text = $"Could not search this PDF: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation))
                _searchCancellation = null;

            cancellation.Dispose();
        }
    }


    private void UpdateSearchMatchCounter()
    {
        SearchMatchCountText.Text = _searchMatches.Count == 0 ||
                                    _activeSearchMatchIndex < 0
            ? "0 of 0"
            : $"{_activeSearchMatchIndex + 1} of {_searchMatches.Count}";
    }


    private async Task NavigateToSearchMatchAsync(int matchIndex)
    {
        if (_session == null || matchIndex < 0 || matchIndex >= _searchMatches.Count)
            return;

        _activeSearchMatchIndex = matchIndex;
        UpdateSearchMatchCounter();

        var match = _searchMatches[matchIndex];
        await NavigateToPageAsync(match.PageNumber, smooth: false);

        var region = match.Regions.FirstOrDefault();
        if (region != null)
        {
            var pixelScale = (96.0 * _session.Zoom) / 72.0;
            var targetOffset = GetPageTopOffset(match.PageNumber) + 8 +
                               region.Y * pixelScale -
                               Math.Max(40, PageScrollViewer.ViewportHeight * 0.32);

            await AnimateScrollToOffsetAsync(Math.Max(0, targetOffset));
            await Dispatcher.InvokeAsync(
                () => UpdateCurrentPageFromViewport(),
                DispatcherPriority.Render);
        }

        RefreshSearchHighlights();
    }


    private async void SearchNext_Click(object sender, RoutedEventArgs e) =>
        await MoveSearchMatchAsync(1);


    private async void SearchPrevious_Click(object sender, RoutedEventArgs e) =>
        await MoveSearchMatchAsync(-1);


    private async Task MoveSearchMatchAsync(int direction)
    {
        if (_searchMatches.Count == 0)
            return;

        var next = (_activeSearchMatchIndex + direction) % _searchMatches.Count;
        if (next < 0)
            next += _searchMatches.Count;

        await NavigateToSearchMatchAsync(next);
    }


    private async void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await MoveSearchMatchAsync(
                (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseSearchPanel();
        }
    }


    private void CloseSearch_Click(object sender, RoutedEventArgs e) => CloseSearchPanel();


    private void CloseSearchPanel()
    {
        _searchCancellation?.Cancel();
        Interlocked.Increment(ref _searchRunId);
        SearchPanel.Visibility = Visibility.Collapsed;

        _suppressSearchTextChanged = true;
        SearchTextBox.Clear();
        _suppressSearchTextChanged = false;

        _searchMatches.Clear();
        _activeSearchMatchIndex = -1;
        SearchMatchCountText.Text = "0 of 0";
        RefreshSearchHighlights();
    }


    private void RefreshSearchHighlights()
    {
        foreach (var viewport in _realizedPageViewports.Values.ToArray())
            DrawSearchHighlightsForPage(viewport.PageNumber, viewport.SearchHighlightLayer);
    }


    private void DrawSearchHighlightsForPage(int pageNumber, Canvas targetCanvas)
    {
        targetCanvas.Children.Clear();
        if (_session == null || _searchMatches.Count == 0)
            return;

        var pixelScale = (96.0 * _session.Zoom) / 72.0;

        for (var matchIndex = 0; matchIndex < _searchMatches.Count; matchIndex++)
        {
            var match = _searchMatches[matchIndex];
            if (match.PageNumber != pageNumber)
                continue;

            var isActive = matchIndex == _activeSearchMatchIndex;
            var fill = isActive
                ? new SolidColorBrush(Color.FromArgb(112, 242, 92, 67))
                : new SolidColorBrush(Color.FromArgb(68, 242, 92, 67));
            var border = new SolidColorBrush(isActive
                ? Color.FromRgb(209, 37, 52)
                : Color.FromArgb(150, 242, 92, 67));
            fill.Freeze();
            border.Freeze();

            foreach (var region in match.Regions)
            {
                var highlight = new Rectangle
                {
                    Width = Math.Max(2, region.Width * pixelScale),
                    Height = Math.Max(2, region.Height * pixelScale),
                    Fill = fill,
                    Stroke = border,
                    StrokeThickness = isActive ? 1.4 : 0.65,
                    IsHitTestVisible = false
                };

                Canvas.SetLeft(highlight, region.X * pixelScale);
                Canvas.SetTop(highlight, region.Y * pixelScale);
                targetCanvas.Children.Add(highlight);
            }
        }
    }


    private void BeginAreaSelection()
    {
        if (_session == null || _isBusy || _isAreaSelecting)
            return;

        ClearPdfTextSelection();
        _selectedMarkupIndex = -1;
        UpdateActionButtons();
        _restoreExtractionPanelAfterArea =
            TextExtractionPanel.Visibility == Visibility.Visible;
        SetTextExtractionPanelVisible(false);
        SearchPanel.Visibility = Visibility.Collapsed;

        _isAreaSelecting = true;
        _areaSelectionRectangle = null;
        _areaSelectionCanvas = null;
        _areaSelectionPageNumber = _currentPage;

        foreach (var viewport in _realizedPageViewports.Values)
        {
            viewport.SelectionLayer.Visibility = Visibility.Visible;
            viewport.SelectionLayer.Cursor = Cursors.Cross;
            viewport.SelectionLayer.Children.Clear();
        }

        ReaderStatusText.Text = "Select Area · Drag over the PDF page to extract text · Esc cancels";
    }


    private void CancelAreaSelection()
    {
        if (!_isAreaSelecting)
            return;

        _isAreaSelecting = false;
        _areaSelectionCanvas?.ReleaseMouseCapture();
        _areaSelectionCanvas = null;
        _areaSelectionRectangle = null;

        foreach (var viewport in _realizedPageViewports.Values)
        {
            viewport.SelectionLayer.Children.Clear();
            viewport.SelectionLayer.Visibility = SelectionOverlayEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;
            viewport.SelectionLayer.Cursor = SelectionToolCursor;
        }

        if (_restoreExtractionPanelAfterArea)
            SetTextExtractionPanelVisible(true);

        _restoreExtractionPanelAfterArea = false;
        ReaderStatusText.Text = "Area selection cancelled.";
    }


    private async Task ExtractSelectedAreaAsync(int pageNumber, Rect selectedRegion)
    {
        var session = _session;
        if (session == null || _isBusy || selectedRegion.Width < 4 || selectedRegion.Height < 4)
            return;

        var sourceZoom = session.Zoom;
        const double ocrZoom = 300.0 / 96.0;
        var runId = Interlocked.Increment(ref _textExtractionRunId);

        _textExtractionCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _textExtractionCancellation = cancellation;

        SetTextExtractionPanelVisible(true);
        TextExtractionTextBox.Clear();
        TextExtractionProgressBar.Value = 0;
        TextExtractionProgressBar.IsIndeterminate = true;
        TextExtractionProgressBar.Visibility = Visibility.Visible;
        TextExtractionStatusText.Text = "Rendering selected region at 300 DPI…";
        CancelExtractionButton.Visibility = Visibility.Visible;
        CancelExtractionButton.IsEnabled = true;
        RunExtractionButtonState(false);

        try
        {
            var rendered = await Task.Run(
                () => session.RenderPageAtZoom(pageNumber, ocrZoom, applyRotation: false),
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();

            var scale = ocrZoom / sourceZoom;
            var left = Math.Clamp(
                (int)Math.Floor(selectedRegion.Left * scale),
                0,
                rendered.PixelWidth - 1);
            var top = Math.Clamp(
                (int)Math.Floor(selectedRegion.Top * scale),
                0,
                rendered.PixelHeight - 1);
            var right = Math.Clamp(
                (int)Math.Ceiling(selectedRegion.Right * scale),
                left + 1,
                rendered.PixelWidth);
            var bottom = Math.Clamp(
                (int)Math.Ceiling(selectedRegion.Bottom * scale),
                top + 1,
                rendered.PixelHeight);

            var cropWidth = right - left;
            var cropHeight = bottom - top;
            var cropStride = checked(cropWidth * 4);
            var croppedPixels = new byte[checked(cropStride * cropHeight)];

            for (var row = 0; row < cropHeight; row++)
            {
                var sourceOffset = checked((top + row) * rendered.Stride + left * 4);
                var targetOffset = checked(row * cropStride);
                Buffer.BlockCopy(
                    rendered.BgraPixels,
                    sourceOffset,
                    croppedPixels,
                    targetOffset,
                    cropStride);
            }

            TextExtractionStatusText.Text =
                $"Running Windows OCR · selected region {cropWidth:N0} × {cropHeight:N0} px · 300 DPI";

            var result = await _textExtractionService.ExtractImageAreaAsync(
                croppedPixels,
                cropWidth,
                cropHeight,
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            if (runId != Volatile.Read(ref _textExtractionRunId))
                return;

            TextExtractionTextBox.Text = result.Text;
            TextExtractionProgressBar.IsIndeterminate = false;
            TextExtractionProgressBar.Value = 100;
            TextExtractionStatusText.Text = string.IsNullOrWhiteSpace(result.Text)
                ? "Area OCR complete · No readable text found · Offline"
                : $"Area OCR complete · {result.Text.Length:N0} characters · 300 DPI · Offline";
        }
        catch (OperationCanceledException)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = "Area extraction cancelled.";
        }
        catch (Exception ex)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = ex.Message;
        }
        finally
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
            {
                TextExtractionProgressBar.IsIndeterminate = false;
                TextExtractionProgressBar.Visibility = Visibility.Collapsed;
                CancelExtractionButton.Visibility = Visibility.Collapsed;
                RunExtractionButtonState(true);
            }

            if (ReferenceEquals(_textExtractionCancellation, cancellation))
                _textExtractionCancellation = null;

            cancellation.Dispose();
        }
    }


    private async void SelectionCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isAreaSelecting && _session != null && !_isBusy && sender is Canvas areaCanvas)
        {
            _areaSelectionCanvas = areaCanvas;
            _areaSelectionPageNumber = _activePageViewport?.PageNumber ?? _currentPage;
            _areaSelectionStart = e.GetPosition(areaCanvas);
            _areaSelectionRectangle = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(45, 242, 92, 67)),
                Stroke = new SolidColorBrush(Color.FromRgb(242, 92, 67)),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 2 },
                IsHitTestVisible = false
            };
            areaCanvas.Children.Clear();
            areaCanvas.Children.Add(_areaSelectionRectangle);
            areaCanvas.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (_session == null || _isBusy || sender is not Canvas sourceCanvas)
            return;

        var point = e.GetPosition(sourceCanvas);
        if (_activeTool == EditorTool.TextSelect)
        {
            e.Handled = true;
            await BeginTextSelectionAsync(sourceCanvas, point);
            return;
        }

        if (_activeTool == EditorTool.BoxSelect)
        {
            BeginBoxSelection(sourceCanvas, point);
            e.Handled = true;
            return;
        }

        if (_activeTool != EditorTool.Select)
            return;

        var cycleOverlaps = Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt);
        var handle = !cycleOverlaps && _selectedMarkupIndex >= 0
            ? GetSelectionHandle(point, GetSelectedBoundsPixels())
            : ResizeHandle.None;

        var targetIndex = handle != ResizeHandle.None
            ? _selectedMarkupIndex
            : FindMarkupAt(point, cycleOverlaps);

        if (targetIndex < 0)
        {
            _selectedMarkupIndex = -1;
            _selectionDragMode = SelectionDragMode.None;
            DrawSelectionHandles();
            UpdateActionButtons();
            e.Handled = true;
            await BeginTextSelectionAsync(sourceCanvas, point);
            return;
        }

        if (_selectedMarkupIndex != targetIndex)
            CloseSelectionActionPopup();
        if (_selectedMarkupIndex != targetIndex &&
            _selectedMarkupColorPopup?.IsOpen == true)
            _selectedMarkupColorPopup.IsOpen = false;

        _selectedMarkupIndex = targetIndex;
        _selectionOriginalMarkup = CloneMarkup(_markups[targetIndex]);
        _selectionSnapshot = CloneMarkups();
        _selectionDragStart = point;
        _activeResizeHandle = handle;
        _selectionDragMode = handle == ResizeHandle.None
            ? SelectionDragMode.Move
            : SelectionDragMode.Resize;
        _selectionChangedDuringDrag = false;
        UpdateActionButtons();

        sourceCanvas.CaptureMouse();
        DrawSelectionHandles();

        ReaderStatusText.Text = _selectionDragMode == SelectionDragMode.Resize
            ? "Reshape layer · Drag a selection handle"
            : "Selected layer · Drag to move/reshape · Alt+click to cycle overlapping marks";

        e.Handled = true;
    }


    private async Task BeginTextSelectionAsync(Canvas sourceCanvas, Point point)
    {
        CloseSelectionActionPopup();
        _boxSelectionCanvas?.ReleaseMouseCapture();
        _boxSelectionCanvas = null;
        _boxSelectionRectangle = null;
        _selectedBoxRegion = null;
        _boxSelectionDragMode = RegionSelectionDragMode.None;
        _textSelectionCanvas = sourceCanvas;
        _selectedPdfTextCanvas = sourceCanvas;
        _textSelectionStart = point;
        _textSelectionPageNumber = _activePageViewport?.PageNumber ?? _currentPage;
        _selectedPdfTextPageNumber = _textSelectionPageNumber;
        _selectedPdfCharacters = Array.Empty<PdfTextCharacter>();
        _selectedPdfText = string.Empty;
        _isTextSelecting = true;

        sourceCanvas.Children.Clear();
        sourceCanvas.CaptureMouse();
        ReaderStatusText.Text = "Text selection · Drag across words, lines or paragraphs";

        try
        {
            await EnsurePageTextCharactersAsync(_textSelectionPageNumber);
            if (_isTextSelecting &&
                ReferenceEquals(_textSelectionCanvas, sourceCanvas) &&
                _textSelectionPageNumber == _currentPage)
            {
                UpdateTextSelection(Mouse.GetPosition(sourceCanvas));
            }
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not read selectable text on this page: {ex.Message}";
        }
    }


    private void CancelTextSelectionDrag()
    {
        _isTextSelecting = false;
        _textSelectionCanvas?.ReleaseMouseCapture();
        _textSelectionCanvas = null;
    }


    private void CancelBoxSelectionDrag()
    {
        _boxSelectionCanvas?.ReleaseMouseCapture();
        _boxSelectionDragMode = RegionSelectionDragMode.None;
        _boxSelectionRectangle = null;

        if (_boxSelectionCanvas != null)
        {
            if (_selectedBoxRegion.HasValue)
                DrawBoxSelectionVisual(_boxSelectionCanvas, _selectedBoxRegion.Value, includeText: true);
            else
                _boxSelectionCanvas.Children.Clear();
        }
    }


    private void BeginBoxSelection(Canvas sourceCanvas, Point point)
    {
        CloseSelectionActionPopup();
        var pageNumber = _activePageViewport?.PageNumber ?? _currentPage;

        if (_selectedBoxRegion.HasValue &&
            _selectedPdfTextPageNumber == pageNumber)
        {
            var region = _selectedBoxRegion.Value;
            var bounds = new MarkupBounds(
                region.Left, region.Top, region.Right, region.Bottom);
            var handle = GetSelectionHandle(point, bounds);

            if (handle != ResizeHandle.None)
            {
                _boxSelectionDragMode = RegionSelectionDragMode.Resize;
                _boxSelectionResizeHandle = handle;
            }
            else if (region.Contains(point))
            {
                _boxSelectionDragMode = RegionSelectionDragMode.Move;
                _boxSelectionResizeHandle = ResizeHandle.None;
            }
        }

        if (_boxSelectionDragMode == RegionSelectionDragMode.None)
        {
            ClearPdfTextSelection();
            _boxSelectionDragMode = RegionSelectionDragMode.Create;
            _selectedPdfTextPageNumber = pageNumber;
            _boxSelectionPageNumber = pageNumber;
            _boxSelectionStart = point;
            _boxSelectionOriginalRegion = Rect.Empty;
            var selectionOutline = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(34, 59, 130, 246)),
                Stroke = new SolidColorBrush(Color.FromRgb(59, 130, 246)),
                StrokeThickness = 1.4,
                StrokeDashArray = new DoubleCollection { 4, 2 },
                IsHitTestVisible = false
            };
            _boxSelectionRectangle = selectionOutline;
            sourceCanvas.Children.Clear();
            sourceCanvas.Children.Add(selectionOutline);
        }
        else
        {
            _boxSelectionOriginalRegion = _selectedBoxRegion!.Value;
            _boxSelectionStart = point;
            _boxSelectionPageNumber = pageNumber;
        }

        _boxSelectionCanvas = sourceCanvas;
        sourceCanvas.CaptureMouse();
        ReaderStatusText.Text = _boxSelectionDragMode switch
        {
            RegionSelectionDragMode.Move => "Box selection · Drag inside the rectangle to move it",
            RegionSelectionDragMode.Resize => "Box selection · Drag a handle to resize the selected area",
            _ => "Box selection · Drag around text or page content"
        };
    }


    private void UpdateBoxSelectionDrag(Point current)
    {
        if (_boxSelectionCanvas == null)
            return;

        Rect region;
        switch (_boxSelectionDragMode)
        {
            case RegionSelectionDragMode.Create:
            {
                var bounds = GetDragBounds(_boxSelectionStart, current, false);
                region = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
                _selectedBoxRegion = region;
                DrawBoxSelectionVisual(_boxSelectionCanvas, region, includeText: false, dashed: true);
                break;
            }
            case RegionSelectionDragMode.Move:
            {
                var dx = current.X - _boxSelectionStart.X;
                var dy = current.Y - _boxSelectionStart.Y;
                region = new Rect(
                    _boxSelectionOriginalRegion.Left + dx,
                    _boxSelectionOriginalRegion.Top + dy,
                    _boxSelectionOriginalRegion.Width,
                    _boxSelectionOriginalRegion.Height);
                region = ClampSelectionRegion(region, _boxSelectionCanvas);
                _selectedBoxRegion = region;
                DrawBoxSelectionVisual(_boxSelectionCanvas, region, includeText: false);
                break;
            }
            case RegionSelectionDragMode.Resize:
            {
                region = ResizeSelectionRegion(
                    _boxSelectionOriginalRegion,
                    _boxSelectionResizeHandle,
                    _boxSelectionStart,
                    current);
                region = ClampSelectionRegion(region, _boxSelectionCanvas);
                _selectedBoxRegion = region;
                DrawBoxSelectionVisual(_boxSelectionCanvas, region, includeText: false);
                break;
            }
        }
    }


    private static Rect ClampSelectionRegion(Rect region, Canvas canvas)
    {
        var width = Math.Max(8, region.Width);
        var height = Math.Max(8, region.Height);
        var maxLeft = Math.Max(0, canvas.ActualWidth - width);
        var maxTop = Math.Max(0, canvas.ActualHeight - height);
        var left = Math.Clamp(region.Left, 0, maxLeft);
        var top = Math.Clamp(region.Top, 0, maxTop);
        return new Rect(left, top, width, height);
    }


    private static Rect ResizeSelectionRegion(
        Rect original,
        ResizeHandle handle,
        Point start,
        Point current)
    {
        var dx = current.X - start.X;
        var dy = current.Y - start.Y;
        var left = original.Left;
        var top = original.Top;
        var right = original.Right;
        var bottom = original.Bottom;
        const double minimumSize = 8;

        if (handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft)
            left = Math.Min(right - minimumSize, original.Left + dx);
        if (handle is ResizeHandle.Right or ResizeHandle.TopRight or ResizeHandle.BottomRight)
            right = Math.Max(left + minimumSize, original.Right + dx);
        if (handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight)
            top = Math.Min(bottom - minimumSize, original.Top + dy);
        if (handle is ResizeHandle.Bottom or ResizeHandle.BottomLeft or ResizeHandle.BottomRight)
            bottom = Math.Max(top + minimumSize, original.Bottom + dy);

        return new Rect(left, top, right - left, bottom - top);
    }


    private void DrawBoxSelectionVisual(
        Canvas canvas,
        Rect region,
        bool includeText,
        bool dashed = false)
    {
        canvas.Children.Clear();

        var area = new Rectangle
        {
            Width = Math.Max(1, region.Width),
            Height = Math.Max(1, region.Height),
            Fill = new SolidColorBrush(Color.FromArgb(32, 59, 130, 246)),
            Stroke = new SolidColorBrush(Color.FromRgb(59, 130, 246)),
            StrokeThickness = 1.35,
            StrokeDashArray = dashed ? new DoubleCollection { 4, 2 } : null,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(area, region.Left);
        Canvas.SetTop(area, region.Top);
        canvas.Children.Add(area);

        if (includeText)
            DrawSelectedTextCharacters(canvas, Color.FromArgb(78, 59, 130, 246));

        if (dashed)
            return;

        const double handleSize = 8;
        var middleX = (region.Left + region.Right) / 2;
        var middleY = (region.Top + region.Bottom) / 2;
        var centers = new[]
        {
            new Point(region.Left, region.Top),
            new Point(middleX, region.Top),
            new Point(region.Right, region.Top),
            new Point(region.Right, middleY),
            new Point(region.Right, region.Bottom),
            new Point(middleX, region.Bottom),
            new Point(region.Left, region.Bottom),
            new Point(region.Left, middleY)
        };

        foreach (var center in centers)
        {
            var handle = new Rectangle
            {
                Width = handleSize,
                Height = handleSize,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                StrokeThickness = 1.2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(handle, center.X - handleSize / 2);
            Canvas.SetTop(handle, center.Y - handleSize / 2);
            canvas.Children.Add(handle);
        }
    }


    private async Task CompleteBoxSelectionAsync(
        Canvas canvas,
        int pageNumber,
        Rect region)
    {
        _selectedBoxRegion = region;
        _boxSelectionPageNumber = pageNumber;
        _selectedPdfTextPageNumber = pageNumber;
        _selectedPdfTextCanvas = canvas;

        try
        {
            var characters = await EnsurePageTextCharactersAsync(pageNumber);
            if (!ReferenceEquals(_selectedPdfTextCanvas, canvas) ||
                !_selectedBoxRegion.HasValue ||
                pageNumber != _currentPage)
                return;

            _selectedPdfCharacters = PdfTextSelectionBuilder.Select(
                characters,
                new PdfTextSelectionRegion(
                    region.Left, region.Top, region.Right, region.Bottom));
            _selectedPdfText = PdfTextSelectionBuilder.BuildText(_selectedPdfCharacters);
            DrawBoxSelectionVisual(canvas, region, includeText: true);
            ShowSelectionActionPopup(canvas, region, boxSelection: true);

            ReaderStatusText.Text = string.IsNullOrWhiteSpace(_selectedPdfText)
                ? "Box selected · No embedded text found · Use Recognize text in area (OCR)"
                : $"Box selected · {_selectedPdfText.Length:N0} text characters";
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not read text in selected area: {ex.Message}";
        }
    }


    private void ClearPdfTextSelection()
    {
        CloseSelectionActionPopup();
        CancelTextSelectionDrag();
        _boxSelectionCanvas?.ReleaseMouseCapture();
        _boxSelectionDragMode = RegionSelectionDragMode.None;
        _boxSelectionRectangle = null;

        var selectedCanvas = _selectedPdfTextCanvas ?? _boxSelectionCanvas;
        selectedCanvas?.Children.Clear();
        _selectedPdfTextCanvas = null;
        _boxSelectionCanvas = null;
        _selectedPdfCharacters = Array.Empty<PdfTextCharacter>();
        _selectedPdfText = string.Empty;
        _selectedPdfTextPageNumber = 0;
        _selectedBoxRegion = null;

        if (_activeTool == EditorTool.Select)
            DrawSelectionHandles();
    }


    private void SelectionCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isAreaSelecting)
        {
            if (_areaSelectionCanvas != null &&
                _areaSelectionRectangle != null &&
                ReferenceEquals(sender, _areaSelectionCanvas))
            {
                var areaCurrent = e.GetPosition(_areaSelectionCanvas);
                var bounds = GetDragBounds(_areaSelectionStart, areaCurrent, false);
                _areaSelectionRectangle.Width = Math.Max(1, bounds.Width);
                _areaSelectionRectangle.Height = Math.Max(1, bounds.Height);
                Canvas.SetLeft(_areaSelectionRectangle, bounds.Left);
                Canvas.SetTop(_areaSelectionRectangle, bounds.Top);
            }
            return;
        }

        if (_boxSelectionDragMode != RegionSelectionDragMode.None &&
            _boxSelectionCanvas != null &&
            ReferenceEquals(sender, _boxSelectionCanvas))
        {
            UpdateBoxSelectionDrag(e.GetPosition(_boxSelectionCanvas));
            return;
        }

        if (_isTextSelecting)
        {
            if (_textSelectionCanvas != null && ReferenceEquals(sender, _textSelectionCanvas))
                UpdateTextSelection(e.GetPosition(_textSelectionCanvas));
            return;
        }

        if (_activeTool != EditorTool.Select ||
            _selectionDragMode == SelectionDragMode.None ||
            _selectionOriginalMarkup == null ||
            _selectionSnapshot == null ||
            _selectedMarkupIndex < 0 ||
            _session == null)
            return;

        var current = e.GetPosition(SelectionCanvas);
        var pointScale = 72.0 / (96.0 * _session.Zoom);
        var dx = (current.X - _selectionDragStart.X) * pointScale;
        var dy = (current.Y - _selectionDragStart.Y) * pointScale;

        PdfMarkup updated;

        if (_selectionDragMode == SelectionDragMode.Move)
        {
            updated = TranslateMarkup(_selectionOriginalMarkup, dx, dy);
        }
        else
        {
            updated = ResizeMarkup(
                _selectionOriginalMarkup,
                _activeResizeHandle,
                _selectionDragStart,
                current,
                pointScale);
        }

        _markups[_selectedMarkupIndex] = updated;
        _selectionChangedDuringDrag = !MarkupEquals(_selectionOriginalMarkup, updated);

        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
    }


    private async void SelectionCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isAreaSelecting && _areaSelectionCanvas != null &&
            _areaSelectionRectangle != null &&
            ReferenceEquals(sender, _areaSelectionCanvas))
        {
            var current = e.GetPosition(_areaSelectionCanvas);
            var bounds = GetDragBounds(_areaSelectionStart, current, false);
            var pageNumber = _areaSelectionPageNumber;
            var selectedRegion = new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

            _areaSelectionCanvas.ReleaseMouseCapture();
            _areaSelectionCanvas.Children.Clear();
            _areaSelectionCanvas = null;
            _areaSelectionRectangle = null;
            _isAreaSelecting = false;

            foreach (var viewport in _realizedPageViewports.Values)
            {
                viewport.SelectionLayer.Visibility = SelectionOverlayEnabled
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                viewport.SelectionLayer.Cursor = SelectionToolCursor;
            }

            if (_restoreExtractionPanelAfterArea)
                SetTextExtractionPanelVisible(true);
            _restoreExtractionPanelAfterArea = false;

            e.Handled = true;

            if (selectedRegion.Width < 8 || selectedRegion.Height < 8)
            {
                TextExtractionStatusText.Text = "Area too small · Drag a larger region to extract text.";
                return;
            }

            _ = ExtractSelectedAreaAsync(pageNumber, selectedRegion);
            return;
        }

        if (_boxSelectionDragMode != RegionSelectionDragMode.None &&
            _boxSelectionCanvas != null &&
            ReferenceEquals(sender, _boxSelectionCanvas))
        {
            var canvas = _boxSelectionCanvas;
            var pageNumber = _boxSelectionPageNumber;
            var mode = _boxSelectionDragMode;
            var current = e.GetPosition(canvas);

            if (mode == RegionSelectionDragMode.Create)
            {
                var bounds = GetDragBounds(_boxSelectionStart, current, false);
                _selectedBoxRegion = new Rect(
                    bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            }

            canvas.ReleaseMouseCapture();
            _boxSelectionRectangle = null;
            _boxSelectionDragMode = RegionSelectionDragMode.None;
            e.Handled = true;

            if (!_selectedBoxRegion.HasValue ||
                _selectedBoxRegion.Value.Width < 8 ||
                _selectedBoxRegion.Value.Height < 8)
            {
                ClearPdfTextSelection();
                ReaderStatusText.Text = "Box selection too small · Drag a larger region.";
                return;
            }

            var region = _selectedBoxRegion.Value;
            await CompleteBoxSelectionAsync(canvas, pageNumber, region);
            return;
        }

        if (_isTextSelecting)
        {
            var canvas = _textSelectionCanvas;
            _isTextSelecting = false;
            canvas?.ReleaseMouseCapture();
            _textSelectionCanvas = null;

            if (canvas != null && _selectedPdfCharacters.Count > 0 &&
                !string.IsNullOrWhiteSpace(_selectedPdfText))
            {
                var bounds = GetSelectedPdfTextBounds();
                ShowSelectionActionPopup(canvas, bounds, boxSelection: false);
                ReaderStatusText.Text =
                    $"Selected {_selectedPdfText.Length:N0} text characters · Choose an action from the floating menu";
            }
            else
            {
                ReaderStatusText.Text =
                    "No selectable text found · Scanned pages can use Box Select and OCR";
            }

            e.Handled = true;
            return;
        }

        if (_selectionDragMode == SelectionDragMode.None)
            return;

        SelectionCanvas.ReleaseMouseCapture();

        if (_selectionChangedDuringDrag && _selectionSnapshot != null)
        {
            PushUndoSnapshot(_selectionSnapshot);
            _isDirty = true;
            DirtyChanged?.Invoke(this, EventArgs.Empty);
            ReaderStatusText.Text = "Layer reshaped · Move or resize again, undo, or save";
        }

        _selectionDragMode = SelectionDragMode.None;
        _activeResizeHandle = ResizeHandle.None;
        _selectionOriginalMarkup = null;
        _selectionSnapshot = null;
        _selectionChangedDuringDrag = false;

        UpdateActionButtons();
        DrawSelectionHandles();
        e.Handled = true;
    }


    private async Task<IReadOnlyList<PdfTextCharacter>> EnsurePageTextCharactersAsync(int pageNumber)
    {
        if (_pageTextCharacters.TryGetValue(pageNumber, out var cached))
            return cached;

        var session = _session ?? throw new InvalidOperationException("No PDF is open.");
        var requestedZoom = session.Zoom;
        var characters = await Task.Run(() => session.GetPageCharacters(pageNumber));

        // A zoom change replaces PDFium's internal page reader. Do not cache
        // character bounds from the old scale after a zoom operation has completed.
        if (!ReferenceEquals(session, _session) ||
            Math.Abs(session.Zoom - requestedZoom) > 0.001)
            return Array.Empty<PdfTextCharacter>();

        _pageTextCharacters[pageNumber] = characters;
        return characters;
    }


    private void UpdateTextSelection(Point current)
    {
        var selectionCanvas = _textSelectionCanvas;
        if (selectionCanvas == null ||
            !_pageTextCharacters.TryGetValue(_textSelectionPageNumber, out var characters))
            return;

        var selected = PdfTextSelectionBuilder.Select(
            characters,
            new PdfTextSelectionRegion(
                _textSelectionStart.X,
                _textSelectionStart.Y,
                current.X,
                current.Y));

        selectionCanvas.Children.Clear();
        _selectedPdfCharacters = selected.ToArray();
        _selectedPdfTextPageNumber = _textSelectionPageNumber;
        _selectedPdfTextCanvas = selectionCanvas;
        _selectedPdfText = PdfTextSelectionBuilder.BuildText(_selectedPdfCharacters);
        DrawSelectedTextCharacters(
            selectionCanvas,
            Color.FromArgb(112, 72, 139, 205));
    }


    private void DrawSelectedTextCharacters(Canvas canvas, Color fillColor)
    {
        var selectionFill = new SolidColorBrush(fillColor);
        selectionFill.Freeze();

        foreach (var character in _selectedPdfCharacters)
        {
            var width = Math.Max(1, character.Right - character.Left);
            var height = Math.Max(1, character.Bottom - character.Top);
            var highlight = new Rectangle
            {
                Width = width,
                Height = height,
                Fill = selectionFill,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(highlight, character.Left);
            Canvas.SetTop(highlight, character.Top);
            canvas.Children.Add(highlight);
        }
    }


    private Rect GetSelectedPdfTextBounds()
    {
        if (_selectedPdfCharacters.Count == 0)
            return Rect.Empty;

        var left = _selectedPdfCharacters.Min(character => character.Left);
        var top = _selectedPdfCharacters.Min(character => character.Top);
        var right = _selectedPdfCharacters.Max(character => character.Right);
        var bottom = _selectedPdfCharacters.Max(character => character.Bottom);
        return new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }


    private async void ExtractText_Click(object sender, RoutedEventArgs e)
    {
        if (SnapshotLibraryPanel.Visibility == Visibility.Visible)
            SetSnapshotLibraryPanelVisible(false);

        var wasVisible = TextExtractionPanel.Visibility == Visibility.Visible;
        SetTextExtractionPanelVisible(!wasVisible);

        if (!wasVisible && _session != null)
        {
            if (ExtractionScopeComboBox.SelectedIndex == 2)
                BeginAreaSelection();
            else if (string.IsNullOrWhiteSpace(TextExtractionTextBox.Text))
                await RunTextExtractionAsync(forceOcr: false);
        }
    }


    private void CloseTextExtractionPanel_Click(object sender, RoutedEventArgs e)
    {
        CancelAreaSelection();
        Interlocked.Increment(ref _textExtractionRunId);
        _textExtractionCancellation?.Cancel();
        TextExtractionProgressBar.IsIndeterminate = false;
        TextExtractionProgressBar.Visibility = Visibility.Collapsed;
        SetTextExtractionPanelVisible(false);
    }


    private void CancelExtraction_Click(object sender, RoutedEventArgs e)
    {
        if (_isAreaSelecting)
            CancelAreaSelection();

        _textExtractionCancellation?.Cancel();
        CancelExtractionButton.IsEnabled = false;
        TextExtractionStatusText.Text = "Cancelling OCR operation...";
    }



    private void ExtractionCurrentPage_Checked(object sender, RoutedEventArgs e)
    {
        if (ExtractionScopeComboBox != null && ExtractionScopeComboBox.SelectedIndex != 0)
            ExtractionScopeComboBox.SelectedIndex = 0;
    }

    private void ExtractionAllPages_Checked(object sender, RoutedEventArgs e)
    {
        if (ExtractionScopeComboBox != null && ExtractionScopeComboBox.SelectedIndex != 1)
            ExtractionScopeComboBox.SelectedIndex = 1;
    }

    private void ExtractionSelectArea_Click(object sender, RoutedEventArgs e)
    {
        if (ExtractionScopeComboBox.SelectedIndex != 2)
            ExtractionScopeComboBox.SelectedIndex = 2;
        else
            BeginAreaSelection();
    }

    private async void RunExtraction_Click(object sender, RoutedEventArgs e)
    {
        if (ExtractionScopeComboBox.SelectedIndex == 2)
        {
            BeginAreaSelection();
            return;
        }

        await RunTextExtractionAsync(forceOcr: false);
    }


    private async void ForceOcr_Click(object sender, RoutedEventArgs e)
    {
        if (ExtractionScopeComboBox.SelectedIndex == 2)
        {
            BeginAreaSelection();
            return;
        }

        await RunTextExtractionAsync(forceOcr: true);
    }


    private void ExtractionScope_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TextExtractionPanel.Visibility != Visibility.Visible ||
            !IsLoaded ||
            _session == null)
        {
            return;
        }

        // Changing Current Page / All Pages configures the scope only.
        // Extraction begins when the user presses Extract.
        if (ExtractionScopeComboBox.SelectedIndex == 2)
            BeginAreaSelection();
    }


    private async Task RunTextExtractionAsync(
        bool forceOcr,
        IReadOnlyList<int>? pageNumbersOverride = null,
        bool copyToClipboard = false)
    {
        if (_session == null || _isBusy)
            return;

        if (pageNumbersOverride is null && ExtractionScopeComboBox.SelectedIndex == 2)
        {
            BeginAreaSelection();
            return;
        }

        var session = _session;
        var requestedPages = pageNumbersOverride ??
            (ExtractionScopeComboBox.SelectedIndex == 1
                ? Enumerable.Range(1, session.PageCount).ToArray()
                : new[] { _currentPage });
        var runId = Interlocked.Increment(ref _textExtractionRunId);

        _textExtractionCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _textExtractionCancellation = cancellation;

        SetTextExtractionPanelVisible(true);
        TextExtractionTextBox.Clear();
        TextExtractionProgressBar.Value = 0;
        TextExtractionProgressBar.IsIndeterminate = false;
        TextExtractionProgressBar.Visibility = Visibility.Visible;
        TextExtractionStatusText.Text = forceOcr
            ? "Running Windows Offline OCR at up to 300 DPI..."
            : "Checking embedded PDF text...";
        CancelExtractionButton.Visibility = Visibility.Visible;
        CancelExtractionButton.IsEnabled = true;
        RunExtractionButtonState(false);

        var progress = new Progress<PdfTextExtractionProgress>(update =>
        {
            if (cancellation.IsCancellationRequested ||
                runId != Volatile.Read(ref _textExtractionRunId))
            {
                return;
            }

            TextExtractionProgressBar.IsIndeterminate = false;
            TextExtractionProgressBar.Value = update.TotalPages == 0
                ? 0
                : Math.Clamp(update.CompletedPages * 100.0 / update.TotalPages, 0, 100);
            TextExtractionStatusText.Text = update.Stage;
        });

        try
        {
            var result = await _textExtractionService.ExtractPagesAsync(
                session,
                requestedPages,
                forceOcr,
                progress,
                cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();
            if (runId != Volatile.Read(ref _textExtractionRunId))
                return;

            TextExtractionTextBox.Text = result.Text;
            TextExtractionProgressBar.IsIndeterminate = false;
            TextExtractionProgressBar.Value = 100;
            TextExtractionStatusText.Text =
                $"Complete · {result.NativePages} native · {result.OcrPages} OCR · {result.TotalPages} page(s) · Offline";

            if (string.IsNullOrWhiteSpace(result.Text))
                TextExtractionStatusText.Text += " · No readable text found";

            if (copyToClipboard && !string.IsNullOrWhiteSpace(result.Text))
            {
                try
                {
                    Clipboard.SetText(result.Text);
                    TextExtractionStatusText.Text += " · Copied to clipboard";
                }
                catch (Exception clipboardException)
                {
                    TextExtractionStatusText.Text += $" · Could not copy: {clipboardException.Message}";
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = "Extraction cancelled.";
        }
        catch (Exception exception)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = exception.Message;
        }
        finally
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
            {
                TextExtractionProgressBar.IsIndeterminate = false;
                TextExtractionProgressBar.Visibility = Visibility.Collapsed;
                CancelExtractionButton.Visibility = Visibility.Collapsed;
                RunExtractionButtonState(true);
            }

            if (ReferenceEquals(_textExtractionCancellation, cancellation))
                _textExtractionCancellation = null;

            cancellation.Dispose();
        }
    }


    private void RunExtractionButtonState(bool enabled)
    {
        RunExtractionButton.IsEnabled = enabled;
        ForceOcrButton.IsEnabled = enabled;
        CopyExtractedTextButton.IsEnabled = enabled;
        OcrCurrentPageCopyButton.IsEnabled = enabled;
        MakeSearchablePdfButton.IsEnabled = enabled;
        TextExtractionTextBox.IsEnabled = true;
        ExtractionScopeComboBox.IsEnabled = enabled;
        ExtractionCurrentPageRadioButton.IsEnabled = enabled;
        ExtractionAllPagesRadioButton.IsEnabled = enabled;
        CancelExtractionButton.IsEnabled = !enabled;
    }


    private async void OcrCurrentPageCopy_Click(object sender, RoutedEventArgs e)
    {
        await RunTextExtractionAsync(
            forceOcr: true,
            pageNumbersOverride: new[] { _currentPage },
            copyToClipboard: true);
    }


    private async void ScannedPdfBannerOcr_Click(object sender, RoutedEventArgs e)
    {
        await RunTextExtractionAsync(
            forceOcr: true,
            pageNumbersOverride: new[] { _currentPage });
    }


    private void DismissScannedPdfBanner_Click(object sender, RoutedEventArgs e)
    {
        _dismissedScannedBannerPages.Add(_currentPage);
        ScannedPdfBanner.Visibility = Visibility.Collapsed;
    }


    private void ScheduleScannedPdfBannerCheck(int pageNumber)
    {
        var session = _session;
        if (session is null || _isDisposed || pageNumber < 1 || pageNumber > session.PageCount)
        {
            ScannedPdfBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (_lastScannedBannerPage == pageNumber)
            return;

        _lastScannedBannerPage = pageNumber;
        var generation = Interlocked.Increment(ref _scannedBannerCheckGeneration);

        if (_dismissedScannedBannerPages.Contains(pageNumber))
        {
            ScannedPdfBanner.Visibility = Visibility.Collapsed;
            return;
        }

        _ = CheckScannedPdfPageAsync(session, pageNumber, generation);
    }


    private async Task CheckScannedPdfPageAsync(
        PdfDocumentSession session,
        int pageNumber,
        int generation)
    {
        try
        {
            var hasNativeText = await Task.Run(
                () => PdfTextExtractionService.ContainsUsefulSelectableText(session.GetPageText(pageNumber)));

            if (_isDisposed ||
                generation != Volatile.Read(ref _scannedBannerCheckGeneration) ||
                !ReferenceEquals(session, _session) ||
                _currentPage != pageNumber)
            {
                return;
            }

            ScannedPdfBanner.Visibility =
                !hasNativeText && !_dismissedScannedBannerPages.Contains(pageNumber)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
        catch (ObjectDisposedException)
        {
            // The document was closed while the background text check was running.
        }
        catch
        {
            if (generation == Volatile.Read(ref _scannedBannerCheckGeneration))
                ScannedPdfBanner.Visibility = Visibility.Collapsed;
        }
    }


    private async void MakeSearchablePdf_Click(object sender, RoutedEventArgs e)
    {
        var session = _session;
        if (session is null || _isBusy)
            return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Make Searchable PDF · Save Copy",
            FileName = Path.GetFileNameWithoutExtension(FilePath) + "-searchable.pdf",
            InitialDirectory = Path.GetDirectoryName(FilePath),
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = ThemeManager.ConfirmBeforeOverwrite,
            CheckPathExists = true
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        var destination = Path.GetFullPath(dialog.FileName);
        if (string.Equals(destination, Path.GetFullPath(FilePath), StringComparison.OrdinalIgnoreCase))
        {
            TextExtractionStatusText.Text = "Searchable PDF export always saves a separate copy. Choose another file name.";
            return;
        }

        var runId = Interlocked.Increment(ref _textExtractionRunId);
        _textExtractionCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _textExtractionCancellation = cancellation;

        SetTextExtractionPanelVisible(true);
        TextExtractionProgressBar.Value = 0;
        TextExtractionProgressBar.IsIndeterminate = true;
        TextExtractionProgressBar.Visibility = Visibility.Visible;
        CancelExtractionButton.Visibility = Visibility.Visible;
        CancelExtractionButton.IsEnabled = true;
        RunExtractionButtonState(false);
        TextExtractionStatusText.Text = "Checking pages for embedded text...";

        try
        {
            var pageNumbers = await Task.Run(() =>
            {
                var scanned = new List<int>();
                for (var page = 1; page <= session.PageCount; page++)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    string text;
                    try
                    {
                        text = session.GetPageText(page);
                    }
                    catch
                    {
                        // If embedded text cannot be read, attempt offline OCR on the rendered page.
                        text = string.Empty;
                    }

                    if (!PdfTextExtractionService.ContainsUsefulSelectableText(text))
                        scanned.Add(page);
                }

                return scanned;
            }, cancellation.Token);

            cancellation.Token.ThrowIfCancellationRequested();

            IReadOnlyList<PdfOcrPageResult> recognisedPages = Array.Empty<PdfOcrPageResult>();
            if (pageNumbers.Count > 0)
            {
                TextExtractionProgressBar.IsIndeterminate = false;
                TextExtractionStatusText.Text = $"Preparing offline OCR · {pageNumbers.Count} scanned page(s)...";

                var progress = new Progress<(int currentPage, int totalPages)>(update =>
                {
                    if (cancellation.IsCancellationRequested ||
                        runId != Volatile.Read(ref _textExtractionRunId))
                    {
                        return;
                    }

                    TextExtractionProgressBar.Value = update.totalPages == 0
                        ? 0
                        : update.currentPage * 100.0 / update.totalPages;
                    TextExtractionStatusText.Text =
                        $"Offline OCR · scanned page {update.currentPage} of {update.totalPages}";
                });

                var ocrDocument = await _windowsOcrService.RecognizePagesAsync(
                    session,
                    pageNumbers,
                    progress,
                    cancellation.Token);
                recognisedPages = ocrDocument.Pages;
            }

            cancellation.Token.ThrowIfCancellationRequested();
            TextExtractionStatusText.Text = "Writing invisible searchable text layer...";
            TextExtractionProgressBar.IsIndeterminate = true;
            CancelExtractionButton.IsEnabled = false;

            var searchablePages = recognisedPages
                .Select(page => new PdfSearchablePageText(
                    page.PageNumber,
                    page.Words.Select(word => new PdfSearchableWord(
                        word.Text,
                        word.Left,
                        word.Top,
                        word.Width,
                        word.Height)).ToArray(),
                    page.RotationDegrees))
                .ToArray();

            // PDFsharp writes to a temporary file and atomically publishes it.
            // Disable cancellation only for this short final commit phase so the
            // UI never reports cancellation after the output copy has been saved.
            await Task.Run(
                () => session.SaveSearchableCopy(destination, searchablePages));

            // Once the atomic writer has published the copy, do not report the
            // operation as cancelled merely because the view unloaded meanwhile.
            if (runId != Volatile.Read(ref _textExtractionRunId))
                return;

            TextExtractionProgressBar.IsIndeterminate = false;
            TextExtractionProgressBar.Value = 100;
            TextExtractionStatusText.Text = pageNumbers.Count == 0
                ? $"No scanned pages detected · searchable copy saved · {Path.GetFileName(destination)}"
                : $"Searchable PDF saved · {recognisedPages.Count} scanned page(s) OCR'd · {Path.GetFileName(destination)}";
        }
        catch (OperationCanceledException)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = "Searchable PDF creation cancelled.";
        }
        catch (Exception exception)
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
                TextExtractionStatusText.Text = exception.Message;
        }
        finally
        {
            if (runId == Volatile.Read(ref _textExtractionRunId))
            {
                TextExtractionProgressBar.IsIndeterminate = false;
                TextExtractionProgressBar.Visibility = Visibility.Collapsed;
                CancelExtractionButton.Visibility = Visibility.Collapsed;
                RunExtractionButtonState(true);
            }

            if (ReferenceEquals(_textExtractionCancellation, cancellation))
                _textExtractionCancellation = null;

            cancellation.Dispose();
        }
    }


    private async void CopyExtractedText_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TextExtractionTextBox.Text))
        {
            TextExtractionStatusText.Text = "There is no extracted text to copy yet.";
            return;
        }

        try
        {
            Clipboard.SetText(TextExtractionTextBox.Text);
            CopyExtractedTextButton.Content = "Copied!";
            TextExtractionStatusText.Text = "Text copied to the Windows clipboard.";
            await Task.Delay(1100);

            if (CopyExtractedTextButton.Content?.ToString() == "Copied!")
                CopyExtractedTextButton.Content = "Copy Text";
        }
        catch (Exception ex)
        {
            TextExtractionStatusText.Text = $"Could not copy text: {ex.Message}";
        }
    }


    private void ExportExtractedText_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TextExtractionTextBox.Text))
        {
            TextExtractionStatusText.Text = "Extract text before exporting a .txt file.";
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export extracted PDF text",
            Filter = "Text files (*.txt)|*.txt",
            DefaultExt = ".txt",
            AddExtension = true,
            FileName = $"{Path.GetFileNameWithoutExtension(FilePath)}-text.txt"
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        try
        {
            File.WriteAllText(dialog.FileName, TextExtractionTextBox.Text, new UTF8Encoding(false));
            TextExtractionStatusText.Text = $"Exported text · {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            TextExtractionStatusText.Text = $"Could not export text: {ex.Message}";
        }
    }


    internal void HandlePageSelectionMouseDown(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        ActivatePageViewport(viewport);
        SelectionCanvas_MouseLeftButtonDown(viewport.SelectionLayer, e);
    }

    internal void HandlePageSelectionMouseMove(PdfPageViewport viewport, MouseEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        SelectionCanvas_MouseMove(viewport.SelectionLayer, e);
    }

    internal void HandlePageSelectionMouseUp(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        SelectionCanvas_MouseLeftButtonUp(viewport.SelectionLayer, e);
    }


}
