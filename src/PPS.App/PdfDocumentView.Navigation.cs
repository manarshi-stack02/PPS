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
    internal void HandlePageLinkActivated(PdfPageLink link)
    {
        if (link.DestinationPage is int destinationPage &&
            destinationPage >= 1 && destinationPage <= PageCount)
        {
            _ = NavigateToPageAsync(destinationPage);
            return;
        }

        if (string.IsNullOrWhiteSpace(link.ExternalUri) ||
            !Uri.TryCreate(link.ExternalUri, UriKind.Absolute, out var uri) ||
            !(uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
              uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            ReaderStatusText.Text = "PPS blocked an unsupported PDF link destination.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ReaderStatusText.Text = $"Could not open this link: {ex.Message}";
        }
    }


    private async void PreviousPage_Click(object sender, RoutedEventArgs e) =>
        await NavigateToPageAsync(_currentPage - 1);


    private async void NextPage_Click(object sender, RoutedEventArgs e) =>
        await NavigateToPageAsync(_currentPage + 1);


    public Task GoToPageAsync(int pageNumber)
    {
        var session = _session;
        if (session is null)
            return Task.CompletedTask;

        if (pageNumber < 1 || pageNumber > session.PageCount)
        {
            ReaderStatusText.Text =
                $"The saved snapshot refers to page {pageNumber}, but this PDF contains {session.PageCount} page(s).";
            return Task.CompletedTask;
        }

        return NavigateToPageAsync(pageNumber);
    }


    private async Task NavigateToPageAsync(int pageNumber, bool smooth = true)
    {
        var session = _session;
        if (session == null || (_isBusy && smooth) ||
            pageNumber < 1 || pageNumber > session.PageCount)
            return;

        // Keep the page top below the 64-DIP floating command capsule clearance.
        var targetOffset = Math.Max(0, GetPageTopOffset(pageNumber) - 64.0);
        if (smooth)
            await AnimateScrollToOffsetAsync(targetOffset);
        else
            PageScrollViewer.ScrollToVerticalOffset(targetOffset);

        await Dispatcher.InvokeAsync(() => UpdateCurrentPageFromViewport(), DispatcherPriority.Render);
        await EnsurePageRenderedAsync(pageNumber);
    }


    private async Task AnimateScrollToOffsetAsync(double targetOffset)
    {
        var version = ++_scrollAnimationVersion;
        var startOffset = PageScrollViewer.VerticalOffset;
        var distance = targetOffset - startOffset;

        if (Math.Abs(distance) < 1.0)
        {
            PageScrollViewer.ScrollToVerticalOffset(targetOffset);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        const double durationMilliseconds = 240;

        while (stopwatch.Elapsed.TotalMilliseconds < durationMilliseconds &&
               version == _scrollAnimationVersion &&
               !_isDisposed)
        {
            var progress = Math.Clamp(stopwatch.Elapsed.TotalMilliseconds / durationMilliseconds, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            PageScrollViewer.ScrollToVerticalOffset(startOffset + distance * eased);
            await Task.Delay(16);
        }

        if (version == _scrollAnimationVersion && !_isDisposed)
            PageScrollViewer.ScrollToVerticalOffset(targetOffset);
    }


    private async void ZoomOut_Click(object sender, RoutedEventArgs e) =>
        await ChangeZoomAsync(-0.10);


    private async void ZoomIn_Click(object sender, RoutedEventArgs e) =>
        await ChangeZoomAsync(0.10);


    private async void PdfDocumentView_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || !PageScrollViewer.IsMouseOver)
            return;

        // Cancel any in-flight page scroll before changing the zoom scale.
        _scrollAnimationVersion++;
        e.Handled = true;
        var anchor = e.GetPosition(PageScrollViewer);
        await ChangeZoomAsync(e.Delta > 0 ? 0.10 : -0.10, anchor);
    }


    private async Task ChangeZoomAsync(double change, Point? viewportAnchor = null)
    {
        var session = _session;
        if (session == null || _isBusy || _isDisposed)
            return;

        var targetZoom = Math.Clamp(
            Math.Round((session.Zoom + change) * 10.0, MidpointRounding.AwayFromZero) / 10.0,
            PdfDocumentSession.MinimumZoom,
            PdfDocumentSession.MaximumZoom);

        await SetZoomAsync(targetZoom, viewportAnchor);
    }


    private async Task SetZoomAsync(double requestedZoom, Point? viewportAnchor = null)
    {
        var session = _session;
        if (session == null || _isBusy || _isDisposed)
            return;

        var targetZoom = Math.Clamp(
            requestedZoom,
            PdfDocumentSession.MinimumZoom,
            PdfDocumentSession.MaximumZoom);

        if (Math.Abs(targetZoom - session.Zoom) < 0.001)
            return;

        var anchor = viewportAnchor ?? new Point(
            Math.Max(0, PageScrollViewer.ViewportWidth / 2),
            Math.Max(0, PageScrollViewer.ViewportHeight / 2));
        var anchorPage = Math.Clamp(_currentPage, 1, session.PageCount);
        var oldItem = _pageItems.ElementAtOrDefault(anchorPage - 1);
        var oldPageHeight = Math.Max(1, oldItem?.PixelHeight ?? 1);
        var oldPageWidth = Math.Max(1, oldItem?.PixelWidth ?? 1);
        var oldFrameOrigin = _activePageViewport?.Frame.TranslatePoint(
            new Point(0, 0), PageScrollViewer) ?? new Point(0, 0);

        var normalizedY = Math.Clamp((anchor.Y - oldFrameOrigin.Y) / oldPageHeight, 0, 1);
        var normalizedX = Math.Clamp((anchor.X - oldFrameOrigin.X) / oldPageWidth, 0, 1);

        SetBusy(true, $"Rendering continuous pages at {targetZoom:P0}...");

        try
        {
            await Task.Run(() => session.SetZoom(targetZoom));
            var dimensions = await Task.Run(() => ReadPageDimensions(session));

            ClearPageBitmapCache();
            _pageTextCharacters.Clear();
            _selectedPdfText = string.Empty;
            SetPageGeometry(dimensions);

            await Dispatcher.InvokeAsync(() =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            }, DispatcherPriority.Loaded);

            var newItem = _pageItems.ElementAtOrDefault(anchorPage - 1);
            var newPageHeight = Math.Max(1, newItem?.PixelHeight ?? oldPageHeight);
            var newPageWidth = Math.Max(1, newItem?.PixelWidth ?? oldPageWidth);
            var newPageTop = GetPageTopOffset(anchorPage) + 8;
            var restoredVerticalOffset = newPageTop + normalizedY * newPageHeight - anchor.Y;

            var newFrameOriginX = _realizedPageViewports.TryGetValue(anchorPage, out var anchorViewport)
                ? anchorViewport.Frame.TranslatePoint(new Point(0, 0), PageScrollViewer).X
                : oldFrameOrigin.X;
            var restoredHorizontalOffset = PageScrollViewer.HorizontalOffset +
                newFrameOriginX + normalizedX * newPageWidth - anchor.X;

            PageScrollViewer.ScrollToVerticalOffset(Math.Max(0, restoredVerticalOffset));
            PageScrollViewer.ScrollToHorizontalOffset(Math.Max(0, restoredHorizontalOffset));

            await Dispatcher.InvokeAsync(() =>
            {
                UpdateCurrentPageFromViewport();
                UpdateCurrentPageToolbar();
            }, DispatcherPriority.Render);
            RequestVisiblePageRenders();
        }
        catch (Exception ex)
        {
            ShowReaderError("Could not change PDF zoom.", ex);
        }
        finally
        {
            SetBusy(false, "PDF opened · Continuous scroll · Offline");
        }
    }


    private async void FitWidth_Click(object sender, RoutedEventArgs e) =>
        await FitToViewportAsync(fitPage: false);


    private async void FitPage_Click(object sender, RoutedEventArgs e) =>
        await FitToViewportAsync(fitPage: true);


    private async void ResetZoom_Click(object sender, RoutedEventArgs e) =>
        await SetZoomAsync(1.0);


    /// <summary>
    /// Opens pages at a useful fit size. Very small saved/default zoom values are
    /// raised to Fit Page, while pages that exceed the viewport are reduced.
    /// This runs before page viewports are realized, avoiding stale first-render
    /// bitmaps when the session's PDFium reader is reopened at the fitted zoom.
    /// </summary>
    private async Task<double?> FitPageOnOpenAsync(PdfDocumentSession session, int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > session.PageCount)
            return null;

        // ActualWidth/ActualHeight are always WPF DIPs for the rendered control.
        // ViewportWidth/ViewportHeight can be logical scroll units when the
        // ScrollViewer delegates scrolling to a VirtualizingStackPanel.
        await Dispatcher.InvokeAsync(
            () =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            },
            DispatcherPriority.ApplicationIdle);

        var viewportWidth = PageScrollViewer.ActualWidth;
        var viewportHeight = PageScrollViewer.ActualHeight;

        if (viewportWidth <= 1 || viewportHeight <= 1)
        {
            ReaderStatusText.Text =
                $"PDF opened · Page auto-fit unavailable (reader size {viewportWidth:0} × {viewportHeight:0} DIP).";
            return null;
        }

        var pageSize = await Task.Run(() => session.GetPageDimensions(pageNumber));
        var currentZoom = session.Zoom;

        var targetZoom = PdfPageZoomCalculator.CalculateFitPageZoom(
            currentZoom,
            pageSize.Width,
            pageSize.Height,
            viewportWidth,
            viewportHeight,
            // Account for the additional 64-DIP page-top clearance below the capsule.
            padding: 116.0);

        if (!double.IsFinite(targetZoom) || targetZoom <= 0)
            return null;

        if (Math.Abs(targetZoom - currentZoom) < 0.005)
            return targetZoom;

        // Always apply the actual page-fit value on first open. Do not preserve
        // a very small saved zoom: that was the reason custom-size pages kept
        // opening as thumbnails despite the available viewport.
        await Task.Run(() => session.SetZoom(targetZoom));

        ReaderStatusText.Text =
            $"Page fit applied · {targetZoom:P0} · reader {viewportWidth:0} × {viewportHeight:0} DIP · page at current zoom {pageSize.Width} × {pageSize.Height} DIP.";

        return targetZoom;
    }


    private async Task FitToViewportAsync(bool fitPage)
    {
        var session = _session;
        if (session == null || _isBusy || _isDisposed)
            return;

        await Dispatcher.InvokeAsync(
            () =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            },
            DispatcherPriority.ApplicationIdle);

        // Use WPF control bounds, not IScrollInfo viewport values. With a
        // VirtualizingStackPanel those values can be expressed in scroll units.
        var viewportWidth = PageScrollViewer.ActualWidth;
        var viewportHeight = PageScrollViewer.ActualHeight;

        if (viewportWidth <= 1 || (fitPage && viewportHeight <= 1))
            return;

        var page = Math.Clamp(_currentPage, 1, session.PageCount);
        var dimensions = await Task.Run(() => session.GetPageDimensions(page));

        var targetZoom = fitPage
            ? PdfPageZoomCalculator.CalculateFitPageZoom(
                session.Zoom,
                dimensions.Width,
                dimensions.Height,
                viewportWidth,
                viewportHeight,
                padding: 100.0)
            : PdfPageZoomCalculator.CalculateFitWidthZoom(
                session.Zoom,
                dimensions.Width,
                viewportWidth);

        await SetZoomAsync(targetZoom);
    }


    private async Task RotateCurrentPageAsync(int degrees)
    {
        var session = _session;
        if (session == null || _isBusy || _isDisposed)
            return;

        var pageNumber = _currentPage;
        try
        {
            session.RotatePage(pageNumber, degrees);
            _renderGeneration++;
            ClearPageBitmapCache();

            var dimensions = await Task.Run(() => ReadPageDimensions(session));
            SetPageGeometry(dimensions);

            await Dispatcher.InvokeAsync(() =>
            {
                PdfPagesItemsControl.UpdateLayout();
                PageScrollViewer.UpdateLayout();
            }, DispatcherPriority.Loaded);

            await NavigateToPageAsync(pageNumber, smooth: false);
            await EnsurePageRenderedAsync(pageNumber);

            ReaderStatusText.Text = $"Page {pageNumber} rotated {(degrees > 0 ? "clockwise" : "counter-clockwise")} · Unsaved PDF contents unchanged";
        }
        catch (Exception ex)
        {
            ShowReaderError("Could not rotate this PDF page.", ex);
        }
    }


    private async void RotateClockwise_Click(object sender, RoutedEventArgs e) =>
        await RotateCurrentPageAsync(90);


    private async void RotateCounterClockwise_Click(object sender, RoutedEventArgs e) =>
        await RotateCurrentPageAsync(-90);


    private void PdfDocumentView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isAreaSelecting)
        {
            CancelAreaSelection();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape &&
            (_isTextSelecting ||
             _boxSelectionDragMode != RegionSelectionDragMode.None ||
             _selectedBoxRegion.HasValue ||
             _selectedPdfCharacters.Count > 0 ||
             _selectionActionPopup?.IsOpen == true))
        {
            ClearPdfTextSelection();
            ReaderStatusText.Text = "PDF selection cleared.";
            e.Handled = true;
            return;
        }

        var textInputFocused = IsTextInputFocused();
        if (!textInputFocused && (e.Key == Key.Delete || e.Key == Key.Back))
        {
            DeleteSelectedMarkup();
            e.Handled = true;
            return;
        }

        var controlPressed = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shiftPressed = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (controlPressed && !textInputFocused)
        {
            if (e.Key == Key.P)
            {
                ShowPrintPreview();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F)
            {
                FocusSearch();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Z && shiftPressed)
            {
                Redo_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Z)
            {
                Undo_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Y)
            {
                Redo_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.C && !string.IsNullOrWhiteSpace(_selectedPdfText))
            {
                try
                {
                    Clipboard.SetText(_selectedPdfText);
                    ReaderStatusText.Text = $"Copied {_selectedPdfText.Length:N0} selected PDF text characters.";
                }
                catch (Exception ex)
                {
                    ReaderStatusText.Text = $"Could not copy selected text: {ex.Message}";
                }

                e.Handled = true;
                return;
            }
        }

        if (!controlPressed && !textInputFocused)
        {
            switch (e.Key)
            {
                case Key.Home:
                    _ = NavigateToPageAsync(1);
                    e.Handled = true;
                    return;
                case Key.End:
                    _ = NavigateToPageAsync(PageCount);
                    e.Handled = true;
                    return;
                case Key.PageUp:
                    _ = NavigateToPageAsync(_currentPage - 1);
                    e.Handled = true;
                    return;
                case Key.PageDown:
                    _ = NavigateToPageAsync(_currentPage + 1);
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key != Key.Space || textInputFocused)
            return;

        if (!_isSpacePanActive)
        {
            _isSpacePanActive = true;
            Mouse.OverrideCursor = Cursors.Hand;
        }

        // Do not let Space activate a focused button or scroll the document.
        e.Handled = true;
    }


    private void PdfDocumentView_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || !_isSpacePanActive)
            return;

        EndSpacePan();
        e.Handled = true;
    }


    private bool IsTextInputFocused()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        while (focused != null)
        {
            if (focused is TextBoxBase or PasswordBox)
                return true;

            if (focused is ComboBox comboBox && comboBox.IsEditable)
                return true;

            focused = VisualTreeHelper.GetParent(focused);
        }

        return false;
    }


    private void PageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _scrollAnimationVersion++;
    }


    private void PageScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isSpacePanActive)
        {
            Keyboard.Focus(this);
            return;
        }

        if (_isBusy)
            return;

        _isPanning = true;
        _panStartPoint = e.GetPosition(PageScrollViewer);
        _panStartHorizontalOffset = PageScrollViewer.HorizontalOffset;
        _panStartVerticalOffset = PageScrollViewer.VerticalOffset;

        PageScrollViewer.CaptureMouse();
        Mouse.OverrideCursor = Cursors.SizeAll;
        e.Handled = true;
    }


    private void PageScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isPanning)
        {
            var current = e.GetPosition(PageScrollViewer);
            var delta = current - _panStartPoint;

            PageScrollViewer.ScrollToHorizontalOffset(_panStartHorizontalOffset - delta.X);
            PageScrollViewer.ScrollToVerticalOffset(_panStartVerticalOffset - delta.Y);
            Mouse.OverrideCursor = Cursors.SizeAll;
            e.Handled = true;
        }
        else if (_isSpacePanActive)
        {
            Mouse.OverrideCursor = Cursors.Hand;
        }
    }


    private void PageScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning)
            return;

        _isPanning = false;
        PageScrollViewer.ReleaseMouseCapture();
        Mouse.OverrideCursor = _isSpacePanActive ? Cursors.Hand : null;
        e.Handled = true;
    }


    private void EndSpacePan()
    {
        _isSpacePanActive = false;
        _isPanning = false;

        if (PageScrollViewer.IsMouseCaptured)
            PageScrollViewer.ReleaseMouseCapture();

        Mouse.OverrideCursor = null;
    }


    private void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        ToggleCurrentPageBookmark();
    }


    private static (int Width, int Height, int RotationDegrees)[] ReadPageDimensions(PdfDocumentSession session)
    {
        var values = new (int Width, int Height, int RotationDegrees)[session.PageCount];
        for (var page = 1; page <= session.PageCount; page++)
        {
            var sourceSize = session.GetPageDimensions(page, applyRotation: false);
            values[page - 1] = (sourceSize.Width, sourceSize.Height, session.GetPageRotation(page));
        }
        return values;
    }


    private void SetPageGeometry((int Width, int Height, int RotationDegrees)[] dimensions)
    {
        _pageItems.Clear();
        _pageTopOffsets.Clear();
        // Reserve 64 DIPs above page one so the floating command capsule never obscures it.
        var top = 64.0;

        foreach (var size in dimensions)
        {
            _pageTopOffsets.Add(top);
            var item = new PdfPageItem(
                _pageItems.Count + 1,
                size.Width,
                size.Height,
                size.RotationDegrees);
            _pageItems.Add(item);
            top += item.PixelHeight + 18.0; // 16px gap plus 2px border.
        }
    }


    private double GetPageTopOffset(int pageNumber)
    {
        var index = pageNumber - 1;
        return index >= 0 && index < _pageTopOffsets.Count ? _pageTopOffsets[index] : 0;
    }


    private int FindFirstPageAtOffset(double offset)
    {
        var low = 0;
        var high = _pageItems.Count - 1;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            var bottom = GetPageTopOffset(middle + 1) + 8 + _pageItems[middle].PixelHeight;
            if (bottom <= offset) low = middle + 1;
            else high = middle;
        }
        return Math.Clamp(low + 1, 1, Math.Max(1, _pageItems.Count));
    }


    internal void RegisterPageViewport(PdfPageViewport viewport)
    {
        if (viewport.PageNumber < 1 || viewport.PageNumber > PageCount) return;

        _realizedPageViewports[viewport.PageNumber] = viewport;
        viewport.SelectionLayer.Visibility = SelectionOverlayEnabled
            ? Visibility.Visible : Visibility.Collapsed;
        viewport.SelectionLayer.Cursor = SelectionToolCursor;
        viewport.MarkupCanvas.Cursor = _activeTool switch
        {
            EditorTool.Select => Cursors.Arrow,
            EditorTool.TextSelect => Cursors.IBeam,
            EditorTool.BoxSelect => Cursors.Cross,
            EditorTool.Pen => Cursors.Pen,
            _ => Cursors.Cross
        };

        if (_pageBitmapCache.TryGetValue(viewport.PageNumber, out var cached))
        {
            TouchPageCache(viewport.PageNumber);
            ApplyPageToViewport(viewport, cached);
        }
        else
        {
            _ = EnsurePageRenderedAsync(viewport.PageNumber);
            DrawMarkupsForPage(viewport.PageNumber, viewport.MarkupCanvas);
        }

        if (viewport.PageNumber == _currentPage)
            ActivatePageViewport(viewport);
    }


    internal void UnregisterPageViewport(PdfPageViewport viewport)
    {
        if (_realizedPageViewports.TryGetValue(viewport.PageNumber, out var current) &&
            ReferenceEquals(current, viewport))
            _realizedPageViewports.Remove(viewport.PageNumber);

        if (ReferenceEquals(_activePageViewport, viewport))
        {
            _activePageViewport = null;
            _renderedPage = null;
        }
    }


    internal void PageViewportPageNumberChanged(PdfPageViewport viewport, int oldPage, int newPage)
    {
        if (_realizedPageViewports.TryGetValue(oldPage, out var existing) &&
            ReferenceEquals(existing, viewport))
            _realizedPageViewports.Remove(oldPage);

        if (newPage > 0 && newPage <= PageCount)
            RegisterPageViewport(viewport);
    }


    internal void ActivatePageViewport(PdfPageViewport viewport)
    {
        if (_session == null || viewport.PageNumber < 1 || viewport.PageNumber > PageCount) return;

        _activePageViewport = viewport;
        var changed = _currentPage != viewport.PageNumber;
        _currentPage = viewport.PageNumber;
        _renderedPage = viewport.RenderedPage ??
            (_pageBitmapCache.TryGetValue(_currentPage, out var cached) ? cached : null);

        if (changed)
        {
            ClearPdfTextSelection();
            _selectedMarkupIndex = -1;
            SelectionCanvas.Children.Clear();
            ThemeManager.RecordLastPage(FilePath, _currentPage);
            UpdateCurrentPageToolbar();
            DrawSelectionHandles();
            UpdateActionButtons();
        }
    }


    private async Task<PdfRenderedPage?> EnsurePageRenderedAsync(int pageNumber)
    {
        if (_session == null || _isDisposed || pageNumber < 1 || pageNumber > PageCount) return null;

        if (_pageBitmapCache.TryGetValue(pageNumber, out var cached))
        {
            TouchPageCache(pageNumber);
            if (_realizedPageViewports.TryGetValue(pageNumber, out var realized))
                ApplyPageToViewport(realized, cached);
            return cached;
        }

        if (!_pageRenderTasks.TryGetValue(pageNumber, out var task))
        {
            var session = _session;
            var generation = _renderGeneration;
            task = RenderPageIntoCacheAsync(session, pageNumber, generation);
            _pageRenderTasks[pageNumber] = task;
        }

        return await task;
    }


    private async Task<PdfRenderedPage?> RenderPageIntoCacheAsync(
        PdfDocumentSession session, int pageNumber, int generation)
    {
        try
        {
            var page = await Task.Run(() => session.RenderPage(pageNumber));
            if (_isDisposed || !ReferenceEquals(session, _session) || generation != _renderGeneration)
                return null;

            CacheRenderedPage(page);
            if (_realizedPageViewports.TryGetValue(pageNumber, out var viewport))
                ApplyPageToViewport(viewport, page);
            return page;
        }
        catch (Exception ex)
        {
            if (pageNumber == _currentPage && !_isDisposed)
                ReaderStatusText.Text = $"Could not render page {pageNumber}: {ex.Message}";
            return null;
        }
        finally
        {
            _pageRenderTasks.Remove(pageNumber);
            if (generation != _renderGeneration && IsPageVisible(pageNumber) && !_isDisposed)
                _ = Dispatcher.BeginInvoke(new Action(() => _ = EnsurePageRenderedAsync(pageNumber)));
        }
    }


    private void CacheRenderedPage(PdfRenderedPage page)
    {
        _pageBitmapCache[page.PageNumber] = page;
        TouchPageCache(page.PageNumber);
        TrimPageBitmapCache();
    }


    private void TouchPageCache(int pageNumber)
    {
        if (_pageCacheNodes.TryGetValue(pageNumber, out var previous))
            _pageCacheLru.Remove(previous);
        _pageCacheNodes[pageNumber] = _pageCacheLru.AddLast(pageNumber);
    }


    private void TrimPageBitmapCache()
    {
        while (_pageBitmapCache.Count > MaximumCachedPageBitmaps)
        {
            var node = _pageCacheLru.First;
            while (node != null && IsPageVisible(node.Value))
                node = node.Next;
            if (node == null) break;

            var pageNumber = node.Value;
            _pageCacheLru.Remove(node);
            _pageCacheNodes.Remove(pageNumber);
            _pageBitmapCache.Remove(pageNumber);
            if (_realizedPageViewports.TryGetValue(pageNumber, out var viewport))
                viewport.ClearRenderedPage();
        }
    }


    private void ClearPageBitmapCache()
    {
        _renderGeneration++;
        _pageBitmapCache.Clear();
        _pageCacheNodes.Clear();
        _pageCacheLru.Clear();
        foreach (var viewport in _realizedPageViewports.Values)
            viewport.ClearRenderedPage();
        _activePageViewport = null;
        _renderedPage = null;
    }


    private void ApplyPageToViewport(PdfPageViewport viewport, PdfRenderedPage page)
    {
        var session = _session;
        viewport.SetRenderedPage(page, session?.GetPageRotation(page.PageNumber) ?? 0);
        DrawMarkupsForPage(page.PageNumber, viewport.MarkupCanvas);
        DrawSearchHighlightsForPage(page.PageNumber, viewport.SearchHighlightLayer);
        viewport.SetFormFields(
            _formFields.Where(field => field.PageNumber == page.PageNumber).ToArray(),
            session?.Zoom ?? 1.0,
            _formValues,
            OnFormFieldChanged);

        if (session != null && _pageLinks.TryGetValue(page.PageNumber, out var links))
            viewport.SetLinks(links, session.Zoom);

        if (page.PageNumber == _currentPage)
        {
            _activePageViewport = viewport;
            _renderedPage = page;
            DrawSelectionHandles();
        }
    }


    private bool IsPageVisible(int pageNumber)
    {
        if (_pageItems.Count == 0 || PageScrollViewer.ViewportHeight <= 0)
            return pageNumber == _currentPage;
        var top = PageScrollViewer.VerticalOffset;
        var bottom = top + PageScrollViewer.ViewportHeight;
        var pageTop = GetPageTopOffset(pageNumber) + 8;
        var pageBottom = pageTop + _pageItems[pageNumber - 1].PixelHeight;
        return pageBottom > top && pageTop < bottom;
    }


    private (int First, int Last) GetVisiblePageRange()
    {
        if (_pageItems.Count == 0 || PageScrollViewer.ViewportHeight <= 0)
            return (_currentPage, _currentPage);

        var top = PageScrollViewer.VerticalOffset;
        var bottom = top + PageScrollViewer.ViewportHeight;
        var first = FindFirstPageAtOffset(top);
        var last = first;
        for (var page = first; page <= _pageItems.Count; page++)
        {
            var pageTop = GetPageTopOffset(page) + 8;
            if (pageTop >= bottom) break;
            if (pageTop + _pageItems[page - 1].PixelHeight > top) last = page;
        }
        return (first, last);
    }


    private void RequestVisiblePageRenders()
    {
        if (_session == null || _pageItems.Count == 0) return;
        var (first, last) = GetVisiblePageRange();
        for (var page = Math.Max(1, first - 1); page <= Math.Min(PageCount, last + 1); page++)
            _ = EnsurePageRenderedAsync(page);
        TrimPageBitmapCache();
    }


    private void PageScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_session == null || _pageItems.Count == 0) return;
        UpdateCurrentPageFromViewport();
        RequestVisiblePageRenders();
    }


    private void UpdateCurrentPageFromViewport()
    {
        if (_pageItems.Count == 0 || PageScrollViewer.ViewportHeight <= 0) return;

        var viewportTop = PageScrollViewer.VerticalOffset;
        var viewportBottom = viewportTop + PageScrollViewer.ViewportHeight;
        var first = FindFirstPageAtOffset(viewportTop);
        var bestPage = first;
        var bestVisible = -1.0;

        for (var page = first; page <= _pageItems.Count; page++)
        {
            var pageTop = GetPageTopOffset(page) + 8;
            if (pageTop >= viewportBottom) break;
            var pageBottom = pageTop + _pageItems[page - 1].PixelHeight;
            var visible = Math.Max(0, Math.Min(pageBottom, viewportBottom) - Math.Max(pageTop, viewportTop));
            if (visible > bestVisible) { bestVisible = visible; bestPage = page; }
        }

        if (bestPage < 1 || bestPage > PageCount || _currentPage == bestPage) return;
        _currentPage = bestPage;
        _selectedMarkupIndex = -1;
        ThemeManager.RecordLastPage(FilePath, _currentPage);

        if (_realizedPageViewports.TryGetValue(_currentPage, out var active))
        {
            _activePageViewport = active;
            _renderedPage = active.RenderedPage ??
                (_pageBitmapCache.TryGetValue(_currentPage, out var cached) ? cached : null);
        }
        else
        {
            _activePageViewport = null;
            _renderedPage = _pageBitmapCache.TryGetValue(_currentPage, out var cached) ? cached : null;
        }

        UpdateCurrentPageToolbar();
        DrawSelectionHandles();
    }


    private void UpdateCurrentPageToolbar()
    {
        if (!PageNumberInput.IsKeyboardFocusWithin)
            PageNumberInput.Text = _currentPage.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PageCountText.Text = PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PageNumberInput.IsEnabled = !_isBusy && _session != null;
        PreviousPageButton.IsEnabled = !_isBusy && _currentPage > 1;
        NextPageButton.IsEnabled = !_isBusy && _currentPage < PageCount;
        ZoomText.Text = $"{(_session?.Zoom ?? 1.0):P0}";
        UpdatePageBookmarkButton();
        ScheduleScannedPdfBannerCheck(_currentPage);
    }


}
