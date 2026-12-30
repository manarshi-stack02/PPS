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
using PPS.App.Controls;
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
    public void SetEditorMode() => SetTool(EditorTool.Highlight);

    public void SaveChanges() => Save_Click(this, new RoutedEventArgs());


    private void OnFormFieldChanged(PdfFormField field, string value)
    {
        if (field.IsReadOnly || _isBusy || _isDisposed)
            return;

        _formValues[field.Name] = value;
        _hasFormEdits = true;
        _isDirty = true;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        UpdateActionButtons();
        ReaderStatusText.Text = $"Form field updated · {field.Name} · Unsaved changes";

        foreach (var viewport in _realizedPageViewports.Values)
        {
            if (viewport.PageNumber != field.PageNumber)
                viewport.RefreshFormValues(_formValues);
        }
    }


    private void SelectTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Select);

    private void TextSelectTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.TextSelect);

    private void BoxSelectTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.BoxSelect);

    private void HighlightTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Highlight);

    private void PenTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Pen);

    private void CoverTool_Click(object sender, RoutedEventArgs e) => SetTool(EditorTool.Cover);


    private void SetTool(EditorTool tool)
    {
        _sampleTarget = SampleTarget.None;
        if (tool != _activeTool)
            ClearPdfTextSelection();
        if (tool is EditorTool.TextSelect or EditorTool.BoxSelect)
        {
            _selectedMarkupIndex = -1;
            DrawSelectionHandles();
        }

        _activeTool = tool;
        var activeStyle = (Style)FindResource("CapsuleActiveToolButtonStyle");
        var idleStyle = (Style)FindResource("CapsuleToolButtonStyle");

        SelectToolButton.Style = tool == EditorTool.Select ? activeStyle : idleStyle;
        TextSelectToolButton.Style = tool == EditorTool.TextSelect ? activeStyle : idleStyle;
        BoxSelectToolButton.Style = tool == EditorTool.BoxSelect ? activeStyle : idleStyle;
        HighlightToolButton.Style = tool == EditorTool.Highlight ? activeStyle : idleStyle;
        PenToolButton.Style = tool == EditorTool.Pen ? activeStyle : idleStyle;
        CoverToolButton.Style = tool == EditorTool.Cover ? activeStyle : idleStyle;

        AnimateToolInspector(HighlightOptionsPanel, tool == EditorTool.Highlight);
        AnimateToolInspector(PenOptionsPanel, tool == EditorTool.Pen);
        AnimateToolInspector(CoverOptionsPanel, tool == EditorTool.Cover);
        AnimateToolInspectorContent(tool);

        foreach (var viewport in _realizedPageViewports.Values)
        {
            viewport.SelectionLayer.Visibility = tool is EditorTool.Select or EditorTool.TextSelect or EditorTool.BoxSelect
                ? Visibility.Visible : Visibility.Collapsed;
            viewport.SelectionLayer.Cursor = tool switch
            {
                EditorTool.TextSelect => Cursors.IBeam,
                EditorTool.BoxSelect => Cursors.Cross,
                _ => Cursors.Arrow
            };
            viewport.MarkupCanvas.Cursor = tool switch
            {
                EditorTool.Select => Cursors.Arrow,
                EditorTool.TextSelect => Cursors.IBeam,
                EditorTool.BoxSelect => Cursors.Cross,
                EditorTool.Pen => Cursors.Pen,
                _ => Cursors.Cross
            };
        }

        SelectionCanvas.Visibility = SelectionOverlayEnabled
            ? Visibility.Visible : Visibility.Collapsed;
        SelectionCanvas.Cursor = SelectionToolCursor;
        AnnotationCanvas.Cursor = tool switch
        {
            EditorTool.Select => Cursors.Arrow,
            EditorTool.TextSelect => Cursors.IBeam,
            EditorTool.BoxSelect => Cursors.Cross,
            EditorTool.Pen => Cursors.Pen,
            _ => Cursors.Cross
        };

        ReaderStatusText.Text = tool switch
        {
            EditorTool.Select => "Annotation selection · Select a mark to move, reshape or delete",
            EditorTool.TextSelect => "Text selection · Drag across PDF text to select words and paragraphs",
            EditorTool.BoxSelect => "Box selection · Drag a rectangle around page content · Resize the selection with its handles",
            EditorTool.Highlight => $"Highlight layer · {ToHex(_highlightColor)} · Draw, then select to reshape",
            EditorTool.Pen => $"Pen tool · {ToHex(_penColor)} · Draw freehand marks",
            EditorTool.Cover => "Cover layer · Choose a shape, fill and border, then draw. Visual cover only; not secure redaction.",
            _ => "Ready"
        };

        DrawSelectionHandles();
        UpdateActionButtons();
    }


    private void HighlightQuickColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string hex ||
            !TryParseColour(hex, out var color))
            return;

        _highlightColor = color;
        HighlightColourValueText.Text = ToHex(_highlightColor);
        SetTool(EditorTool.Highlight);
        if (ReaderStatusText != null)
            ReaderStatusText.Text = $"Highlight colour · {ToHex(_highlightColor)}";
    }


    private void HighlightMoreColors_Click(object sender, RoutedEventArgs e)
    {
        // Colour changes are made directly in the inline HSL inspector.
        SetTool(EditorTool.Highlight);
        HighlightColorSpectrum.Focus();
    }


    private void HighlightSpectrum_SelectedColorChanged(object? sender, SelectedColorChangedEventArgs e)
    {
        _highlightColor = e.NewColor;
        if (HighlightColourValueText != null)
            HighlightColourValueText.Text = ToHex(_highlightColor);
        ReaderStatusText.Text = $"Highlight colour · {ToHex(_highlightColor)}";
    }


    private void PenSpectrum_SelectedColorChanged(object? sender, SelectedColorChangedEventArgs e)
    {
        _penColor = e.NewColor;
        UpdateColourButtons();
        if (ReaderStatusText != null)
            ReaderStatusText.Text = $"Pen colour · {ToHex(_penColor)}";
    }


    private void CoverSpectrum_SelectedColorChanged(object? sender, SelectedColorChangedEventArgs e)
    {
        if (_isEditingCoverBorder)
        {
            _coverBorderColor = e.NewColor;
            if (ReaderStatusText != null)
                ReaderStatusText.Text = $"Cover border · {ToHex(_coverBorderColor)}";
        }
        else
        {
            _coverFillColor = e.NewColor;
            if (ReaderStatusText != null)
                ReaderStatusText.Text = $"Cover fill · {ToHex(_coverFillColor)}";
        }

        UpdateColourButtons();
    }


    private void InitializeSelectedMarkupColorPopup()
    {
        var spectrum = new HslColorSpectrumControl
        {
            Width = 248,
            ShowEyedropper = false,
            PresetColors = new[]
            {
                Color.FromRgb(255, 245, 72),
                Color.FromRgb(105, 220, 112),
                Color.FromRgb(255, 164, 64),
                Color.FromRgb(255, 105, 173),
                Color.FromRgb(86, 160, 255),
                Color.FromRgb(181, 132, 255)
            }
        };
        spectrum.SelectedColorChanged += SelectedMarkupColorPicker_SelectedColorChanged;

        var chrome = new Border
        {
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Child = spectrum
        };
        chrome.SetResourceReference(Border.BackgroundProperty, "FloatingGlassBgBrush");
        chrome.SetResourceReference(Border.BorderBrushProperty, "FloatingGlassBorderBrush");
        chrome.SetResourceReference(Border.EffectProperty, "PdfPageShadowEffect");

        _selectedMarkupColorSpectrum = spectrum;
        _selectedMarkupColorPopup = new Popup
        {
            Placement = PlacementMode.Bottom,
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.Fade,
            Child = chrome
        };
        _selectedMarkupColorPopup.Closed += (_, _) => _selectionColorUndoRecorded = false;
    }


    private void UpdateSelectionActionBar(bool hasSelectedMarkup)
    {
        if (SelectionActionsPanel == null)
            return;

        SelectionActionsPanel.Visibility = hasSelectedMarkup
            ? Visibility.Visible : Visibility.Collapsed;
        SelectionActionsDivider.Visibility = hasSelectedMarkup
            ? Visibility.Visible : Visibility.Collapsed;
        if (!hasSelectedMarkup)
        {
            if (_selectedMarkupColorPopup?.IsOpen == true)
                _selectedMarkupColorPopup.IsOpen = false;
            return;
        }

        var markup = _markups[_selectedMarkupIndex];
        var isCover = markup.Kind is PdfMarkupKind.Cover or PdfMarkupKind.CoverPen;
        var primaryColor = markup.Kind == PdfMarkupKind.Pen
            ? FromArgb(markup.BorderArgb)
            : FromArgb(markup.FillArgb);

        SelectedMarkupColorText.Text = isCover ? "Fill" : "Colour";
        SelectedMarkupColorSwatch.Fill = new SolidColorBrush(primaryColor);
        SelectedMarkupBorderColorButton.Visibility = isCover
            ? Visibility.Visible : Visibility.Collapsed;
        SelectedMarkupBorderColorButton.IsEnabled = isCover;
        SelectedMarkupBorderColorSwatch.Fill = new SolidColorBrush(FromArgb(markup.BorderArgb));
    }


    private void SelectedMarkupColor_Click(object sender, RoutedEventArgs e)
    {
        if (!HasSelectedMarkupOnPage(_currentPage))
            return;

        var markup = _markups[_selectedMarkupIndex];
        var target = markup.Kind is PdfMarkupKind.Cover or PdfMarkupKind.CoverPen
            ? SelectedMarkupColorTarget.CoverFill
            : SelectedMarkupColorTarget.Primary;
        OpenSelectedMarkupColorPicker(sender as FrameworkElement, target);
    }


    private void SelectedMarkupBorderColor_Click(object sender, RoutedEventArgs e)
    {
        if (!HasSelectedMarkupOnPage(_currentPage))
            return;

        OpenSelectedMarkupColorPicker(
            sender as FrameworkElement,
            SelectedMarkupColorTarget.CoverBorder);
    }


    private void OpenSelectedMarkupColorPicker(
        FrameworkElement? anchor,
        SelectedMarkupColorTarget target)
    {
        if (anchor == null || _selectedMarkupColorPopup == null ||
            _selectedMarkupColorSpectrum == null ||
            !HasSelectedMarkupOnPage(_currentPage))
            return;

        var markup = _markups[_selectedMarkupIndex];
        var color = target switch
        {
            SelectedMarkupColorTarget.CoverBorder => FromArgb(markup.BorderArgb),
            SelectedMarkupColorTarget.Primary when markup.Kind == PdfMarkupKind.Pen =>
                FromArgb(markup.BorderArgb),
            _ => FromArgb(markup.FillArgb)
        };

        _selectedMarkupColorTarget = target;
        _selectionColorUndoRecorded = false;
        _isSyncingSelectedMarkupColorPicker = true;
        _selectedMarkupColorSpectrum.SelectedColor = color;
        _isSyncingSelectedMarkupColorPicker = false;

        _selectedMarkupColorPopup.PlacementTarget = anchor;
        _selectedMarkupColorPopup.HorizontalOffset = 0;
        _selectedMarkupColorPopup.VerticalOffset = 5;
        _selectedMarkupColorPopup.IsOpen = true;
    }


    private void SelectedMarkupColorPicker_SelectedColorChanged(
        object? sender,
        SelectedColorChangedEventArgs e)
    {
        if (_isSyncingSelectedMarkupColorPicker ||
            !HasSelectedMarkupOnPage(_currentPage))
            return;

        var index = _selectedMarkupIndex;
        var original = _markups[index];
        var updated = _selectedMarkupColorTarget switch
        {
            SelectedMarkupColorTarget.CoverBorder =>
                original with { BorderArgb = ToArgb(e.NewColor) },
            SelectedMarkupColorTarget.CoverFill =>
                original with { FillArgb = ToArgb(e.NewColor) },
            SelectedMarkupColorTarget.Primary when original.Kind == PdfMarkupKind.Highlight =>
                original with { FillArgb = ToArgb(e.NewColor, (byte)(original.FillArgb >> 24)) },
            SelectedMarkupColorTarget.Primary when original.Kind == PdfMarkupKind.Pen =>
                original with { BorderArgb = ToArgb(e.NewColor) },
            _ => original with { FillArgb = ToArgb(e.NewColor) }
        };

        if (MarkupEquals(original, updated))
            return;

        if (!_selectionColorUndoRecorded)
        {
            _markupHistory.RecordBeforeChange(CloneMarkups());
            _selectionColorUndoRecorded = true;
        }

        _markups[index] = updated;

        switch (_selectedMarkupColorTarget)
        {
            case SelectedMarkupColorTarget.Primary when original.Kind == PdfMarkupKind.Highlight:
                _highlightColor = e.NewColor;
                if (HighlightColorSpectrum != null)
                    HighlightColorSpectrum.SelectedColor = e.NewColor;
                break;
            case SelectedMarkupColorTarget.Primary when original.Kind == PdfMarkupKind.Pen:
                _penColor = e.NewColor;
                if (PenColorSpectrum != null)
                    PenColorSpectrum.SelectedColor = e.NewColor;
                break;
            case SelectedMarkupColorTarget.CoverBorder:
                _isEditingCoverBorder = true;
                _coverBorderColor = e.NewColor;
                if (CoverColorSpectrum != null)
                    CoverColorSpectrum.SelectedColor = e.NewColor;
                break;
            default:
                _isEditingCoverBorder = false;
                _coverFillColor = e.NewColor;
                if (CoverColorSpectrum != null)
                    CoverColorSpectrum.SelectedColor = e.NewColor;
                break;
        }

        DrawMarkupsForCurrentPage();
        UpdateColourButtons();
        MarkDocumentDirty();
    }


    private void CoverColorTarget_Checked(object sender, RoutedEventArgs e)
    {
        if (sender == CoverBorderTargetButton)
            _isEditingCoverBorder = true;
        else if (sender == CoverFillTargetButton)
            _isEditingCoverBorder = false;

        if (CoverColorSpectrum != null)
            CoverColorSpectrum.SelectedColor = _isEditingCoverBorder ? _coverBorderColor : _coverFillColor;
    }


    private void CoverSpectrum_PickFromPageRequested(object sender, RoutedEventArgs e)
    {
        if (_isEditingCoverBorder)
            SampleBorderColor_Click(sender, e);
        else
            SampleFillColor_Click(sender, e);
    }


    private void PenSpectrum_PickFromPageRequested(object sender, RoutedEventArgs e)
    {
        if (_renderedPage == null)
        {
            ReaderStatusText.Text = "Open a PDF page before sampling a colour.";
            return;
        }

        _sampleTarget = SampleTarget.Pen;
        AnnotationCanvas.Cursor = Cursors.Cross;
        ReaderStatusText.Text = "Colour picker · Click any point on the visible PDF page to sample the pen colour.";
    }


    private void HighlightOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HighlightOpacitySlider == null)
            return;

        _highlightOpacityPercent = Math.Clamp(HighlightOpacitySlider.Value, 5, 100);
        if (HighlightOpacityText != null)
            HighlightOpacityText.Text = $"{_highlightOpacityPercent:0}%";
        if (ReaderStatusText != null)
            ReaderStatusText.Text = $"Highlight opacity · {_highlightOpacityPercent:0}%";
    }


    private void UpdatePenWidthPreview()
    {
        if (PenWidthSlider == null || PenWidthPreviewDot == null)
            return;

        var size = Math.Clamp(PenWidthSlider.Value * 1.8, 3.5, 14);
        PenWidthPreviewDot.Width = size;
        PenWidthPreviewDot.Height = size;
    }


    private void CoverShape_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CoverShapeComboBox.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string shapeName ||
            !Enum.TryParse(shapeName, out PdfMarkupShape shape))
            return;

        _selectedCoverShape = shape;
        if (_activeTool == EditorTool.Cover)
            ReaderStatusText.Text = $"Cover shape · {shapeName}";
    }


    private void FillColor_Click(object sender, RoutedEventArgs e)
    {
        CoverFillTargetButton.IsChecked = true;
        _isEditingCoverBorder = false;
        CoverColorSpectrum.SelectedColor = _coverFillColor;
    }


    private void BorderColor_Click(object sender, RoutedEventArgs e)
    {
        CoverBorderTargetButton.IsChecked = true;
        _isEditingCoverBorder = true;
        CoverColorSpectrum.SelectedColor = _coverBorderColor;
    }


    private void SampleFillColor_Click(object sender, RoutedEventArgs e)
    {
        if (_renderedPage == null)
        {
            ReaderStatusText.Text = "Open a PDF page before sampling a colour.";
            return;
        }

        _sampleTarget = SampleTarget.CoverFill;
        AnnotationCanvas.Cursor = Cursors.Cross;
        ReaderStatusText.Text = "Colour picker · Click any point on the visible PDF page to sample the cover fill.";
    }


    private void SampleBorderColor_Click(object sender, RoutedEventArgs e)
    {
        if (_renderedPage == null)
        {
            ReaderStatusText.Text = "Open a PDF page before sampling a colour.";
            return;
        }

        _sampleTarget = SampleTarget.CoverBorder;
        AnnotationCanvas.Cursor = Cursors.Cross;
        ReaderStatusText.Text = "Colour picker · Click any point on the visible PDF page to sample the cover border.";
    }


    private void BorderWidth_Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BorderWidthText != null)
            BorderWidthText.Text = $"{BorderWidthSlider.Value:0} pt";
    }


    private void PenColor_Click(object sender, RoutedEventArgs e)
    {
        PenColorSpectrum.SelectedColor = _penColor;
        SetTool(EditorTool.Pen);
    }


    private void PenWidth_Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PenWidthText != null && PenWidthSlider != null)
            PenWidthText.Text = $"{PenWidthSlider.Value:0.0} pt";
        UpdatePenWidthPreview();
    }


    private void UpdateColourButtons()
    {
        if (FillColorButton == null || BorderColorButton == null)
            return;

        FillColorButton.Content = CreateColourButtonContent(_coverFillColor, "Fill");
        BorderColorButton.Content = CreateColourButtonContent(_coverBorderColor, "Border");
        PenColorButton.Content = CreateColourButtonContent(_penColor, "Pen");

        if (HighlightColorSpectrum != null && HighlightColorSpectrum.SelectedColor != _highlightColor)
            HighlightColorSpectrum.SelectedColor = _highlightColor;
        if (PenColorSpectrum != null && PenColorSpectrum.SelectedColor != _penColor)
            PenColorSpectrum.SelectedColor = _penColor;
        if (CoverColorSpectrum != null)
        {
            var targetColor = _isEditingCoverBorder ? _coverBorderColor : _coverFillColor;
            if (CoverColorSpectrum.SelectedColor != targetColor)
                CoverColorSpectrum.SelectedColor = targetColor;
        }
    }


    private static StackPanel CreateColourButtonContent(Color color, string label)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        panel.Children.Add(new Border
        {
            Width = 15,
            Height = 13,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(color),
            BorderBrush = new SolidColorBrush(Color.FromRgb(150, 150, 155)),
            BorderThickness = new Thickness(0.7),
            Margin = new Thickness(0, 0, 5, 0)
        });

        panel.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center
        });

        return panel;
    }


    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_session == null || _isBusy || _activeTool == EditorTool.Select)
            return;

        var point = e.GetPosition(AnnotationCanvas);

        if (_sampleTarget != SampleTarget.None)
        {
            SampleColourAt(point);
            e.Handled = true;
            return;
        }

        _drawStart = point;
        _isDrawing = true;
        AnnotationCanvas.CaptureMouse();

        if (_activeTool == EditorTool.Pen)
        {
            _draftPenLine = new Polyline
            {
                Stroke = new SolidColorBrush(_penColor),
                StrokeThickness = BorderWidthToPixels(PenWidthSlider.Value),
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            _draftPenLine.Points.Add(_drawStart);
            AnnotationCanvas.Children.Add(_draftPenLine);
        }
        else if (_activeTool == EditorTool.Highlight)
        {
            _draftHighlight = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(
                    (byte)Math.Clamp((int)Math.Round(_highlightOpacityPercent * 255.0 / 100.0), 0, 255),
                    _highlightColor.R, _highlightColor.G, _highlightColor.B)),
                StrokeThickness = 0
            };

            Canvas.SetLeft(_draftHighlight, _drawStart.X);
            Canvas.SetTop(_draftHighlight, _drawStart.Y);
            AnnotationCanvas.Children.Add(_draftHighlight);
        }
        else if (_selectedCoverShape == PdfMarkupShape.Freehand)
        {
            _draftCoverPolygon = CreateCoverPolygon();
            _draftCoverPolygon.Points.Add(_drawStart);
            AnnotationCanvas.Children.Add(_draftCoverPolygon);
        }
        else
        {
            _draftCoverShape = CreateCoverShape(
                _selectedCoverShape,
                _coverFillColor,
                _coverBorderColor,
                BorderWidthSlider.Value);

            Canvas.SetLeft(_draftCoverShape, _drawStart.X);
            Canvas.SetTop(_draftCoverShape, _drawStart.Y);
            AnnotationCanvas.Children.Add(_draftCoverShape);
        }

        e.Handled = true;
    }


    private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_sampleTarget != SampleTarget.None)
        {
            AnnotationCanvas.Cursor = Cursors.Cross;
            return;
        }

        if (!_isDrawing || _session == null)
            return;

        var current = e.GetPosition(AnnotationCanvas);

        if (_activeTool == EditorTool.Pen && _draftPenLine != null)
        {
            AddPointIfMoved(_draftPenLine.Points, current, 1.5);
        }
        else if (_activeTool == EditorTool.Highlight && _draftHighlight != null)
        {
            UpdateDraftRectangle(current);
        }
        else if (_activeTool == EditorTool.Cover &&
                 _selectedCoverShape == PdfMarkupShape.Freehand &&
                 _draftCoverPolygon != null)
        {
            AddPointIfMoved(_draftCoverPolygon.Points, current, 2.0);

            // Close automatically when the stroke returns to its starting point.
            if (_draftCoverPolygon.Points.Count >= 5 &&
                Distance(current, _drawStart) <= 14)
            {
                CommitFreehandCover();
            }
        }
        else if (_draftCoverShape != null)
        {
            UpdateDraftCoverShape(current);
        }
    }


    private void AnnotationCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawing || _session == null)
            return;

        var end = e.GetPosition(AnnotationCanvas);
        _isDrawing = false;
        AnnotationCanvas.ReleaseMouseCapture();

        var pointScale = 72.0 / (96.0 * _session.Zoom);

        if (_activeTool == EditorTool.Pen && _draftPenLine != null)
        {
            var points = _draftPenLine.Points
                .Select(point => new PdfMarkupPoint(point.X * pointScale, point.Y * pointScale))
                .ToArray();

            if (points.Length >= 2)
            {
                AddMarkup(new PdfMarkup(
                    _currentPage, PdfMarkupKind.Pen,
                    0, 0, 0, 0, points)
                {
                    BorderArgb = ToArgb(_penColor),
                    PenWidth = PenWidthSlider.Value
                });
            }
        }
        else if (_activeTool == EditorTool.Highlight && _draftHighlight != null)
        {
            var bounds = GetDragBounds(_drawStart, end, false);

            if (bounds.Width >= 3 && bounds.Height >= 3)
            {
                AddMarkup(new PdfMarkup(
                    _currentPage, PdfMarkupKind.Highlight,
                    bounds.Left * pointScale,
                    bounds.Top * pointScale,
                    bounds.Width * pointScale,
                    bounds.Height * pointScale,
                    Array.Empty<PdfMarkupPoint>())
                {
                    FillArgb = ToArgb(_highlightColor,
                        (byte)Math.Clamp((int)Math.Round(_highlightOpacityPercent * 255.0 / 100.0), 0, 255))
                });
            }
        }
        else if (_activeTool == EditorTool.Cover &&
                 _selectedCoverShape == PdfMarkupShape.Freehand &&
                 _draftCoverPolygon != null)
        {
            // A Polygon is closed automatically from the final point back to the first.
            CommitFreehandCover();
            e.Handled = true;
            return;
        }
        else if (_activeTool == EditorTool.Cover && _draftCoverShape != null)
        {
            var preserveSquare = IsSquareShape(_selectedCoverShape);
            var bounds = GetDragBounds(_drawStart, end, preserveSquare);

            if (bounds.Width >= 3 && bounds.Height >= 3)
            {
                AddMarkup(new PdfMarkup(
                    _currentPage, PdfMarkupKind.Cover,
                    bounds.Left * pointScale,
                    bounds.Top * pointScale,
                    bounds.Width * pointScale,
                    bounds.Height * pointScale,
                    Array.Empty<PdfMarkupPoint>())
                {
                    Shape = _selectedCoverShape,
                    FillArgb = ToArgb(_coverFillColor),
                    BorderArgb = ToArgb(_coverBorderColor),
                    BorderWidth = BorderWidthSlider.Value
                });
            }
        }

        ClearDraftShapes();
        DrawMarkupsForCurrentPage();
        UpdateActionButtons();
    }


    private void CommitFreehandCover()
    {
        if (_draftCoverPolygon == null || _session == null)
            return;

        var visualPoints = _draftCoverPolygon.Points.ToList();
        if (visualPoints.Count > 1 && Distance(visualPoints[0], visualPoints[^1]) <= 14)
            visualPoints.RemoveAt(visualPoints.Count - 1);

        if (visualPoints.Count < 3)
        {
            _isDrawing = false;
            AnnotationCanvas.ReleaseMouseCapture();
            ClearDraftShapes();
            DrawMarkupsForCurrentPage();
            return;
        }

        var pointScale = 72.0 / (96.0 * _session.Zoom);
        var pdfPoints = visualPoints
            .Select(point => new PdfMarkupPoint(point.X * pointScale, point.Y * pointScale))
            .ToArray();

        var left = pdfPoints.Min(point => point.X);
        var top = pdfPoints.Min(point => point.Y);
        var right = pdfPoints.Max(point => point.X);
        var bottom = pdfPoints.Max(point => point.Y);

        _isDrawing = false;
        AnnotationCanvas.ReleaseMouseCapture();

        AddMarkup(new PdfMarkup(
            _currentPage, PdfMarkupKind.CoverPen,
            left, top, right - left, bottom - top, pdfPoints)
        {
            Shape = PdfMarkupShape.Freehand,
            FillArgb = ToArgb(_coverFillColor),
            BorderArgb = ToArgb(_coverBorderColor),
            BorderWidth = BorderWidthSlider.Value
        });

        ClearDraftShapes();
        DrawMarkupsForCurrentPage();
        ReaderStatusText.Text = "Closed freehand cover layer · Select it to reshape";
    }


    private static void AddPointIfMoved(PointCollection points, Point current, double minimumDistance)
    {
        if (points.Count == 0 || Distance(points[^1], current) >= minimumDistance)
            points.Add(current);
    }


    private static double Distance(Point first, Point second)
    {
        var dx = second.X - first.X;
        var dy = second.Y - first.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }


    private void UpdateDraftRectangle(Point current)
    {
        if (_draftHighlight == null)
            return;

        var bounds = GetDragBounds(_drawStart, current, false);
        Canvas.SetLeft(_draftHighlight, bounds.Left);
        Canvas.SetTop(_draftHighlight, bounds.Top);
        _draftHighlight.Width = bounds.Width;
        _draftHighlight.Height = bounds.Height;
    }


    private void UpdateDraftCoverShape(Point current)
    {
        if (_draftCoverShape == null)
            return;

        var bounds = GetDragBounds(_drawStart, current, IsSquareShape(_selectedCoverShape));

        Canvas.SetLeft(_draftCoverShape, bounds.Left);
        Canvas.SetTop(_draftCoverShape, bounds.Top);
        _draftCoverShape.Width = bounds.Width;
        _draftCoverShape.Height = bounds.Height;

        if (_draftCoverShape is Polygon polygon &&
            _selectedCoverShape == PdfMarkupShape.Trapezium)
        {
            polygon.Points = CreateTrapeziumPoints(bounds.Width, bounds.Height);
        }
    }


    private Polygon CreateCoverPolygon()
    {
        return new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(
                215, _coverFillColor.R, _coverFillColor.G, _coverFillColor.B)),
            Stroke = BorderWidthSlider.Value > 0
                ? new SolidColorBrush(_coverBorderColor)
                : Brushes.Transparent,
            StrokeThickness = BorderWidthToPixels(BorderWidthSlider.Value),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
    }


    private Shape CreateCoverShape(
        PdfMarkupShape shape,
        Color fill,
        Color border,
        double borderWidth)
    {
        Shape visual = shape switch
        {
            PdfMarkupShape.Circle => new Ellipse(),
            PdfMarkupShape.Trapezium => new Polygon(),
            PdfMarkupShape.RoundedRectangle or PdfMarkupShape.RoundedSquare =>
                new Rectangle { RadiusX = 14, RadiusY = 14 },
            _ => new Rectangle()
        };

        visual.Fill = new SolidColorBrush(fill);
        visual.Stroke = borderWidth > 0
            ? new SolidColorBrush(border)
            : Brushes.Transparent;
        visual.StrokeThickness = BorderWidthToPixels(borderWidth);
        visual.StrokeLineJoin = PenLineJoin.Round;
        return visual;
    }


    private static bool IsSquareShape(PdfMarkupShape shape) =>
        shape is PdfMarkupShape.Square or
                 PdfMarkupShape.RoundedSquare or
                 PdfMarkupShape.Circle;


    private static PointCollection CreateTrapeziumPoints(double width, double height)
    {
        var inset = width * 0.20;
        return
        [
            new Point(inset, 0),
            new Point(width - inset, 0),
            new Point(width, height),
            new Point(0, height)
        ];
    }


    private double BorderWidthToPixels(double points) =>
        points * (96.0 * (_session?.Zoom ?? 1.0) / 72.0);


    private static (double Left, double Top, double Width, double Height) GetDragBounds(
        Point start,
        Point end,
        bool square)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var width = Math.Abs(dx);
        var height = Math.Abs(dy);

        if (square)
        {
            var size = Math.Max(width, height);
            width = size;
            height = size;
        }

        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);

        return (left, top, width, height);
    }


    private int FindMarkupAt(Point point, bool cycleOverlaps = false)
    {
        if (_session == null)
            return -1;

        var pixelScale = (96.0 * _session.Zoom) / 72.0;
        var hits = Enumerable.Range(0, _markups.Count)
            .Where(index => _markups[index].PageNumber == _currentPage &&
                            MarkupContainsPoint(_markups[index], point, pixelScale))
            .OrderByDescending(index => _markups[index].Kind switch
            {
                PdfMarkupKind.Highlight => 0,
                PdfMarkupKind.Pen => 1,
                PdfMarkupKind.Cover or PdfMarkupKind.CoverPen => 2,
                _ => 1
            })
            .ThenByDescending(index => index)
            .ToList();

        if (hits.Count == 0)
            return -1;

        if (cycleOverlaps && hits.Count > 1)
        {
            var selectedPosition = hits.IndexOf(_selectedMarkupIndex);
            return hits[(selectedPosition + 1) % hits.Count];
        }

        return hits[0];
    }


    private bool MarkupContainsPoint(PdfMarkup markup, Point point, double pixelScale)
    {
        const double baseTolerance = 6.0;
        var bounds = MarkupBoundsToPixels(markup);

        if (markup.Kind == PdfMarkupKind.Pen)
        {
            var points = markup.Points
                .Select(p => new Point(p.X * pixelScale, p.Y * pixelScale))
                .ToArray();
            var tolerance = Math.Max(baseTolerance, markup.PenWidth * pixelScale / 2.0 + 3.0);
            return IsPointNearPolyline(point, points, tolerance, closePath: false);
        }

        if (markup.Kind == PdfMarkupKind.CoverPen)
        {
            var points = markup.Points
                .Select(p => new Point(p.X * pixelScale, p.Y * pixelScale))
                .ToArray();
            return IsPointInsidePolygon(point, points) ||
                   IsPointNearPolyline(point, points,
                       baseTolerance + markup.BorderWidth * pixelScale / 2.0,
                       closePath: true);
        }

        if (markup.Kind == PdfMarkupKind.Cover && markup.Shape == PdfMarkupShape.Circle)
        {
            var radiusX = Math.Max(1.0, bounds.Width / 2.0) + baseTolerance;
            var radiusY = Math.Max(1.0, bounds.Height / 2.0) + baseTolerance;
            var normalizedX = (point.X - (bounds.Left + bounds.Right) / 2.0) / radiusX;
            var normalizedY = (point.Y - (bounds.Top + bounds.Bottom) / 2.0) / radiusY;
            return normalizedX * normalizedX + normalizedY * normalizedY <= 1.0;
        }

        if (markup.Kind == PdfMarkupKind.Cover && markup.Shape == PdfMarkupShape.Trapezium)
        {
            var polygon = CreateTrapeziumPoints(bounds.Width, bounds.Height)
                .Select(p => new Point(bounds.Left + p.X, bounds.Top + p.Y))
                .ToArray();
            return IsPointInsidePolygon(point, polygon) ||
                   IsPointNearPolyline(point, polygon, baseTolerance, closePath: true);
        }

        var hitBounds = new Rect(
            bounds.Left - baseTolerance,
            bounds.Top - baseTolerance,
            Math.Max(1.0, bounds.Width) + baseTolerance * 2.0,
            Math.Max(1.0, bounds.Height) + baseTolerance * 2.0);
        return hitBounds.Contains(point);
    }


    private static bool IsPointNearPolyline(
        Point point,
        IReadOnlyList<Point> points,
        double tolerance,
        bool closePath)
    {
        if (points.Count == 0)
            return false;

        if (points.Count == 1)
            return Distance(point, points[0]) <= tolerance;

        for (var index = 1; index < points.Count; index++)
        {
            if (DistanceToSegment(point, points[index - 1], points[index]) <= tolerance)
                return true;
        }

        return closePath &&
               DistanceToSegment(point, points[^1], points[0]) <= tolerance;
    }


    private static double DistanceToSegment(Point point, Point start, Point end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var lengthSquared = dx * dx + dy * dy;

        if (lengthSquared <= 0.0001)
            return Distance(point, start);

        var projection = Math.Clamp(
            ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared,
            0.0, 1.0);
        var nearest = new Point(start.X + projection * dx, start.Y + projection * dy);
        return Distance(point, nearest);
    }


    private static bool IsPointInsidePolygon(Point point, IReadOnlyList<Point> polygon)
    {
        if (polygon.Count < 3)
            return false;

        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var current = polygon[i];
            var previous = polygon[j];

            var crosses = (current.Y > point.Y) != (previous.Y > point.Y);
            if (crosses)
            {
                var intersectionX =
                    (previous.X - current.X) * (point.Y - current.Y) /
                    (previous.Y - current.Y) + current.X;
                if (point.X < intersectionX)
                    inside = !inside;
            }
        }

        return inside;
    }


    private MarkupBounds GetSelectedBoundsPixels()
    {
        if (_selectedMarkupIndex < 0 || _selectedMarkupIndex >= _markups.Count)
            return new MarkupBounds(0, 0, 0, 0);

        return MarkupBoundsToPixels(_markups[_selectedMarkupIndex]);
    }


    private MarkupBounds MarkupBoundsToPixels(PdfMarkup markup)
    {
        var bounds = GetMarkupBounds(markup);
        var scale = (96.0 * (_session?.Zoom ?? 1.0)) / 72.0;

        return new MarkupBounds(
            bounds.Left * scale,
            bounds.Top * scale,
            bounds.Right * scale,
            bounds.Bottom * scale);
    }


    private static MarkupBounds GetMarkupBounds(PdfMarkup markup)
    {
        if (markup.Width > 0.001 || markup.Height > 0.001)
        {
            return new MarkupBounds(
                markup.X,
                markup.Y,
                markup.X + markup.Width,
                markup.Y + markup.Height);
        }

        if (markup.Points.Count > 0)
        {
            return new MarkupBounds(
                markup.Points.Min(point => point.X),
                markup.Points.Min(point => point.Y),
                markup.Points.Max(point => point.X),
                markup.Points.Max(point => point.Y));
        }

        return new MarkupBounds(markup.X, markup.Y, markup.X, markup.Y);
    }


    private static ResizeHandle GetSelectionHandle(Point point, MarkupBounds bounds)
    {
        const double radius = 8;
        var middleX = (bounds.Left + bounds.Right) / 2;
        var middleY = (bounds.Top + bounds.Bottom) / 2;

        var handles = new[]
        {
            (ResizeHandle.TopLeft, new Point(bounds.Left, bounds.Top)),
            (ResizeHandle.Top, new Point(middleX, bounds.Top)),
            (ResizeHandle.TopRight, new Point(bounds.Right, bounds.Top)),
            (ResizeHandle.Right, new Point(bounds.Right, middleY)),
            (ResizeHandle.BottomRight, new Point(bounds.Right, bounds.Bottom)),
            (ResizeHandle.Bottom, new Point(middleX, bounds.Bottom)),
            (ResizeHandle.BottomLeft, new Point(bounds.Left, bounds.Bottom)),
            (ResizeHandle.Left, new Point(bounds.Left, middleY))
        };

        foreach (var (handle, center) in handles)
        {
            if (Math.Abs(point.X - center.X) <= radius &&
                Math.Abs(point.Y - center.Y) <= radius)
                return handle;
        }

        return ResizeHandle.None;
    }


    private void DrawSelectionHandles()
    {
        if (SelectionCanvas == null)
            return;

        SelectionCanvas.Children.Clear();

        if (_activeTool != EditorTool.Select ||
            _selectedMarkupIndex < 0 ||
            _selectedMarkupIndex >= _markups.Count ||
            _markups[_selectedMarkupIndex].PageNumber != _currentPage ||
            _session == null)
            return;

        var bounds = GetSelectedBoundsPixels();
        if (bounds.Width < 1)
            return;
        if (bounds.Height < 1)
            bounds = new MarkupBounds(
                bounds.Left,
                bounds.Top - 4,
                bounds.Right,
                bounds.Bottom + 4);

        var outline = new Rectangle
        {
            Width = bounds.Width,
            Height = bounds.Height,
            Fill = Brushes.Transparent,
            Stroke = (Brush)FindResource("AccentBrush"),
            StrokeThickness = 1.2,
            StrokeDashArray = new DoubleCollection { 4, 2 },
            IsHitTestVisible = false
        };
        Canvas.SetLeft(outline, bounds.Left);
        Canvas.SetTop(outline, bounds.Top);
        SelectionCanvas.Children.Add(outline);

        const double handleSize = 8;
        var middleX = (bounds.Left + bounds.Right) / 2;
        var middleY = (bounds.Top + bounds.Bottom) / 2;

        var centers = new[]
        {
            new Point(bounds.Left, bounds.Top),
            new Point(middleX, bounds.Top),
            new Point(bounds.Right, bounds.Top),
            new Point(bounds.Right, middleY),
            new Point(bounds.Right, bounds.Bottom),
            new Point(middleX, bounds.Bottom),
            new Point(bounds.Left, bounds.Bottom),
            new Point(bounds.Left, middleY)
        };

        foreach (var center in centers)
        {
            var handle = new Rectangle
            {
                Width = handleSize,
                Height = handleSize,
                Fill = Brushes.White,
                Stroke = (Brush)FindResource("AccentBrush"),
                StrokeThickness = 1.2,
                IsHitTestVisible = false
            };

            Canvas.SetLeft(handle, center.X - handleSize / 2);
            Canvas.SetTop(handle, center.Y - handleSize / 2);
            SelectionCanvas.Children.Add(handle);
        }
    }


    private static PdfMarkup TranslateMarkup(PdfMarkup original, double dx, double dy)
    {
        var bounds = GetMarkupBounds(original);

        var points = original.Points
            .Select(point => new PdfMarkupPoint(point.X + dx, point.Y + dy))
            .ToArray();

        return original with
        {
            X = bounds.Left + dx,
            Y = bounds.Top + dy,
            Width = bounds.Width,
            Height = bounds.Height,
            Points = points
        };
    }


    private PdfMarkup ResizeMarkup(
        PdfMarkup original,
        ResizeHandle handle,
        Point dragStart,
        Point current,
        double pointScale)
    {
        var bounds = GetMarkupBounds(original);
        var startX = dragStart.X * pointScale;
        var startY = dragStart.Y * pointScale;
        var currentX = current.X * pointScale;
        var currentY = current.Y * pointScale;

        var left = bounds.Left;
        var top = bounds.Top;
        var right = bounds.Right;
        var bottom = bounds.Bottom;

        const double minimumSize = 2;

        var horizontalDelta = currentX - startX;
        var verticalDelta = currentY - startY;

        if (handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft)
            left = Math.Min(right - minimumSize, bounds.Left + horizontalDelta);
        if (handle is ResizeHandle.Right or ResizeHandle.TopRight or ResizeHandle.BottomRight)
            right = Math.Max(left + minimumSize, bounds.Right + horizontalDelta);
        if (handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight)
            top = Math.Min(bottom - minimumSize, bounds.Top + verticalDelta);
        if (handle is ResizeHandle.Bottom or ResizeHandle.BottomLeft or ResizeHandle.BottomRight)
            bottom = Math.Max(top + minimumSize, bounds.Bottom + verticalDelta);

        if (IsSquareShape(original.Shape) && original.Kind == PdfMarkupKind.Cover)
        {
            var size = Math.Max(right - left, bottom - top);
            var centerX = handle is ResizeHandle.Left or ResizeHandle.TopLeft or ResizeHandle.BottomLeft
                ? right - size
                : left;
            var centerY = handle is ResizeHandle.Top or ResizeHandle.TopLeft or ResizeHandle.TopRight
                ? bottom - size
                : top;

            left = centerX;
            top = centerY;
            right = centerX + size;
            bottom = centerY + size;
        }

        var newBounds = new MarkupBounds(left, top, right, bottom);
        return TransformMarkup(original, bounds, newBounds);
    }


    private static PdfMarkup TransformMarkup(
        PdfMarkup original,
        MarkupBounds oldBounds,
        MarkupBounds newBounds)
    {
        var scaleX = oldBounds.Width > 0.001
            ? newBounds.Width / oldBounds.Width
            : 1.0;
        var scaleY = oldBounds.Height > 0.001
            ? newBounds.Height / oldBounds.Height
            : 1.0;

        var points = original.Points
            .Select(point => new PdfMarkupPoint(
                newBounds.Left + (point.X - oldBounds.Left) * scaleX,
                newBounds.Top + (point.Y - oldBounds.Top) * scaleY))
            .ToArray();

        return original with
        {
            X = newBounds.Left,
            Y = newBounds.Top,
            Width = newBounds.Width,
            Height = newBounds.Height,
            Points = points
        };
    }


    private List<PdfMarkup> CloneMarkups() =>
        _markups.Select(CloneMarkup).ToList();


    private static PdfMarkup CloneMarkup(PdfMarkup markup) =>
        markup with { Points = markup.Points.ToArray() };


    private static bool MarkupEquals(PdfMarkup first, PdfMarkup second)
    {
        return first.PageNumber == second.PageNumber &&
               first.Kind == second.Kind &&
               Math.Abs(first.X - second.X) < 0.001 &&
               Math.Abs(first.Y - second.Y) < 0.001 &&
               Math.Abs(first.Width - second.Width) < 0.001 &&
               Math.Abs(first.Height - second.Height) < 0.001 &&
               first.FillArgb == second.FillArgb &&
               first.BorderArgb == second.BorderArgb &&
               Math.Abs(first.BorderWidth - second.BorderWidth) < 0.001 &&
               first.Shape == second.Shape &&
               Math.Abs(first.PenWidth - second.PenWidth) < 0.001 &&
               first.Points.SequenceEqual(second.Points);
    }


    private static bool MarkupListsEqual(IReadOnlyList<PdfMarkup> first, IReadOnlyList<PdfMarkup> second)
    {
        if (first.Count != second.Count)
            return false;

        for (var index = 0; index < first.Count; index++)
        {
            if (!MarkupEquals(first[index], second[index]))
                return false;
        }

        return true;
    }


    internal void HandlePageSelectionRightClick(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        if (_activeTool != EditorTool.Select || _session == null || _isBusy)
            return;

        ActivatePageViewport(viewport);
        _selectedMarkupIndex = FindMarkupAt(e.GetPosition(viewport.SelectionLayer));
        DrawSelectionHandles();
        UpdateActionButtons();

        ReaderStatusText.Text = _selectedMarkupIndex >= 0
            ? "Annotation selected · Press Delete or right-click to remove"
            : "No annotation at this location";
    }


    internal bool HasSelectedMarkupOnPage(int pageNumber) =>
        _selectedMarkupIndex >= 0 &&
        _selectedMarkupIndex < _markups.Count &&
        _markups[_selectedMarkupIndex].PageNumber == pageNumber;


    internal void DeleteSelectedMarkup()
    {
        if (_isBusy || _activeTool != EditorTool.Select ||
            _selectedMarkupIndex < 0 || _selectedMarkupIndex >= _markups.Count ||
            _markups[_selectedMarkupIndex].PageNumber != _currentPage)
            return;

        var deletedMarkup = _markups[_selectedMarkupIndex];
        _markupHistory.RecordBeforeDelete(CloneMarkups());
        _markups.RemoveAt(_selectedMarkupIndex);

        _selectedMarkupIndex = -1;
        _selectionDragMode = SelectionDragMode.None;
        _selectionOriginalMarkup = null;
        _selectionSnapshot = null;
        _selectionChangedDuringDrag = false;

        MarkDocumentDirty();
        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
        UpdateActionButtons();
        ReaderStatusText.Text = $"{deletedMarkup.Kind} annotation deleted · Ctrl+Z to restore";
    }


    private void DeleteSelectedMarkup_Click(object sender, RoutedEventArgs e) =>
        DeleteSelectedMarkup();


    private void AddMarkup(PdfMarkup markup)
    {
        PushUndoSnapshot();
        _markups.Add(markup);
        _selectedMarkupIndex = _markups.Count - 1;
        MarkDocumentDirty();
        DrawSelectionHandles();
        UpdateActionButtons();
    }


    private void PushUndoSnapshot()
    {
        _markupHistory.RecordBeforeChange(CloneMarkups());
        UpdateActionButtons();
    }


    private void PushUndoSnapshot(List<PdfMarkup> snapshot)
    {
        _markupHistory.RecordSnapshot(snapshot);
        UpdateActionButtons();
    }


    private void MarkDocumentDirty()
    {
        _isDirty = _markupHistory.CanUndo;
        UpdateActionButtons();
        DirtyChanged?.Invoke(this, EventArgs.Empty);

        if (_isDirty)
            ReaderStatusText.Text = "Editable mark layer · Undo, select to reshape, or save to commit";
    }


    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!_markupHistory.CanUndo || _isBusy)
            return;

        var previous = _markupHistory.Undo(CloneMarkups());
        if (previous == null)
            return;

        _markups.Clear();
        _markups.AddRange(previous);
        _selectedMarkupIndex = -1;
        _isDirty = _markupHistory.CanUndo;

        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
        UpdateActionButtons();
        DirtyChanged?.Invoke(this, EventArgs.Empty);

        ReaderStatusText.Text = _isDirty
            ? "Last action undone · Earlier unsaved changes remain"
            : "All unsaved annotation changes undone";
    }


    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (!_markupHistory.CanRedo || _isBusy)
            return;

        var next = _markupHistory.Redo(CloneMarkups());
        if (next == null)
            return;

        _markups.Clear();
        _markups.AddRange(next);
        _selectedMarkupIndex = -1;
        _isDirty = _markupHistory.CanUndo;

        DrawMarkupsForCurrentPage();
        DrawSelectionHandles();
        UpdateActionButtons();
        DirtyChanged?.Invoke(this, EventArgs.Empty);
        ReaderStatusText.Text = "Last annotation action redone";
    }


    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        await SaveToPathAsync(FilePath, isSaveAs: false);
    }


    private async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _isBusy)
            return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save PDF As",
            FileName = Path.GetFileName(FilePath),
            InitialDirectory = Path.GetDirectoryName(FilePath),
            Filter = "PDF documents (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = ThemeManager.ConfirmBeforeOverwrite,
            CheckPathExists = true
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        await SaveToPathAsync(dialog.FileName, isSaveAs: true);
    }


    private async Task SaveToPathAsync(string destinationPath, bool isSaveAs)
    {
        var hasPendingEdits = _isDirty && (_markups.Count > 0 || _hasFormEdits);

        if (_session == null || _isBusy || (!hasPendingEdits && !isSaveAs))
            return;

        var sourcePath = FilePath;
        var destinationFullPath = Path.GetFullPath(destinationPath);
        var destinationIsCurrentFile = string.Equals(
            Path.GetFullPath(sourcePath),
            destinationFullPath,
            StringComparison.OrdinalIgnoreCase);

        if (!hasPendingEdits && destinationIsCurrentFile)
        {
            ReaderStatusText.Text = "This is already the current PDF file · No changes to save";
            return;
        }

        // Save As already has a destination/overwrite confirmation in the native
        // file dialog. Do not ask the user to confirm the same copy a second time.
        // Keep the safety confirmation for in-place Save, which replaces the source.
        if (hasPendingEdits && !isSaveAs)
        {
            const string prompt =
                "Save the annotation layers and filled form values into the current PDF? This updates the original file. " +
                "Existing digital signatures may become invalid. Cover patches are visual overlays, not secure redaction.";

            var confirmed = StudioDialogService.Confirm(
                Window.GetWindow(this),
                "Save PDF changes",
                prompt,
                "Save changes",
                "Cancel");

            if (!confirmed)
                return;
        }

        var destinationDirectory = Path.GetDirectoryName(destinationFullPath);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            ShowReaderError("The destination folder is invalid.", new IOException("A destination folder could not be determined."));
            return;
        }

        Directory.CreateDirectory(destinationDirectory);

        var temporaryPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileNameWithoutExtension(destinationFullPath)}.{Guid.NewGuid():N}.pps-tmp.pdf");

        var snapshot = CloneMarkups();
        var formValuesSnapshot = _hasFormEdits
            ? new Dictionary<string, string>(_formValues, StringComparer.Ordinal)
            : null;
        var pageRotations = _session.GetPageRotationsSnapshot();

        SetBusy(true, isSaveAs
            ? "Creating your PDF copy..."
            : "Saving annotation layers into the PDF...");

        try
        {
            if (snapshot.Count > 0 || formValuesSnapshot is { Count: > 0 })
            {
                await Task.Run(() => _session!.SaveWithMarkups(
                    temporaryPath,
                    snapshot,
                    formValuesSnapshot));
            }
            else
            {
                // Save As without edits should be a byte-for-byte copy, not a needless PDF rewrite.
                await Task.Run(() => File.Copy(sourcePath, temporaryPath, overwrite: true));
            }

            if (destinationIsCurrentFile)
            {
                _session.Dispose();
                _session = null;
            }

            File.Move(temporaryPath, destinationFullPath, overwrite: true);

            if (!destinationIsCurrentFile)
            {
                _session?.Dispose();
                _session = null;
            }

            if (!destinationIsCurrentFile)
            {
                FilePath = destinationFullPath;
                FilePathChanged?.Invoke(this, EventArgs.Empty);
            }

            _session = await Task.Run(() => CreateDocumentSession(FilePath, pageRotations));

            _markups.Clear();
            _markupHistory.Clear();
            _pageTextCharacters.Clear();
            _selectedPdfText = string.Empty;
            _selectedMarkupIndex = -1;
            _hasFormEdits = false;
            _isDirty = false;
            _formFields.Clear();
            _formFields.AddRange(await Task.Run(() => _session.GetFormFields()));
            _formValues.Clear();
            foreach (var fieldGroup in _formFields.GroupBy(field => field.Name, StringComparer.Ordinal))
                _formValues[fieldGroup.Key] = fieldGroup.First().Value;

            var pageNumber = Math.Clamp(_currentPage, 1, _session.PageCount);
            _currentPage = pageNumber;
            var page = await Task.Run(() => _session.RenderPage(_currentPage));
            DisplayPage(page);

            SetBusy(false, isSaveAs
                ? $"Saved PDF copy · {Path.GetFileName(FilePath)}"
                : "Saved into the current PDF · Offline");

            DirtyChanged?.Invoke(this, EventArgs.Empty);
            DocumentSaved?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            if (_session == null && File.Exists(FilePath))
            {
                try
                {
                    _session = await Task.Run(() => CreateDocumentSession(FilePath, pageRotations));
                    var pageNumber = Math.Clamp(_currentPage, 1, _session.PageCount);
                    _currentPage = pageNumber;
                    var restoredPage = await Task.Run(() => _session.RenderPage(_currentPage));
                    DisplayPage(restoredPage);
                }
                catch
                {
                    // Retain the original error and preserve the last known document path.
                }
            }

            ShowReaderError(
                isSaveAs
                    ? "Could not create the new PDF copy. The original PDF has been kept."
                    : "Could not save changes into this PDF. The original PDF has been kept where possible.",
                ex);

            SetBusy(false, "Save failed · Original file retained where possible");
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Best-effort temporary-file cleanup.
            }

            UpdateActionButtons();
        }
    }


    private void DrawMarkupsForCurrentPage() =>
        DrawMarkupsForPage(_currentPage, AnnotationCanvas);


    private void DrawMarkupsForPage(int pageNumber, Canvas targetCanvas)
    {
        if (_session == null)
            return;

        targetCanvas.Children.Clear();
        var pixelScale = (96.0 * _session.Zoom) / 72.0;
        var drawOrder = 0;

        foreach (var markup in PdfMarkupRenderOrder.Order(
                     _markups.Where(item => item.PageNumber == pageNumber)))
        {
            var fillColor = FromArgb(markup.FillArgb);
            var borderColor = FromArgb(markup.BorderArgb);
            var borderThickness = BorderWidthToPixels(markup.BorderWidth);

            if (markup.Kind == PdfMarkupKind.Pen)
            {
                var line = new Polyline
                {
                    Stroke = new SolidColorBrush(borderColor),
                    StrokeThickness = Math.Max(1, markup.PenWidth * pixelScale),
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };

                foreach (var point in markup.Points)
                    line.Points.Add(new Point(point.X * pixelScale, point.Y * pixelScale));

                Canvas.SetZIndex(line, drawOrder++);
                targetCanvas.Children.Add(line);
                continue;
            }

            if (markup.Kind == PdfMarkupKind.CoverPen)
            {
                var polygon = new Polygon
                {
                    Fill = new SolidColorBrush(fillColor),
                    Stroke = markup.BorderWidth > 0
                        ? new SolidColorBrush(borderColor)
                        : Brushes.Transparent,
                    StrokeThickness = borderThickness,
                    StrokeLineJoin = PenLineJoin.Round
                };

                foreach (var point in markup.Points)
                    polygon.Points.Add(new Point(point.X * pixelScale, point.Y * pixelScale));

                Canvas.SetZIndex(polygon, drawOrder++);
                targetCanvas.Children.Add(polygon);
                continue;
            }

            var visual = markup.Kind == PdfMarkupKind.Highlight
                ? (Shape)new Rectangle()
                : CreateCoverShape(markup.Shape, fillColor, borderColor, markup.BorderWidth);

            visual.Width = Math.Abs(markup.Width) * pixelScale;
            visual.Height = Math.Abs(markup.Height) * pixelScale;

            if (markup.Kind == PdfMarkupKind.Highlight)
            {
                visual.Fill = new SolidColorBrush(fillColor);
                visual.Stroke = Brushes.Transparent;
                visual.StrokeThickness = 0;
            }

            if (visual is Polygon trapezium && markup.Shape == PdfMarkupShape.Trapezium)
                trapezium.Points = CreateTrapeziumPoints(visual.Width, visual.Height);

            Canvas.SetLeft(visual, markup.X * pixelScale);
            Canvas.SetTop(visual, markup.Y * pixelScale);
            Canvas.SetZIndex(visual, drawOrder++);
            targetCanvas.Children.Add(visual);
        }
    }


    private void SampleColourAt(Point point)
    {
        var page = _renderedPage;
        if (page == null)
            return;

        var rasterScaleX = page.PixelWidth / Math.Max(1.0, page.LayoutWidthDip);
        var rasterScaleY = page.PixelHeight / Math.Max(1.0, page.LayoutHeightDip);
        var x = Math.Clamp((int)Math.Round(point.X * rasterScaleX), 0, page.PixelWidth - 1);
        var y = Math.Clamp((int)Math.Round(point.Y * rasterScaleY), 0, page.PixelHeight - 1);
        var offset = checked(y * page.Stride + x * 4);

        if (offset < 0 || offset + 3 >= page.BgraPixels.Length)
            return;

        var sampled = Color.FromRgb(
            page.BgraPixels[offset + 2],
            page.BgraPixels[offset + 1],
            page.BgraPixels[offset]);

        if (_sampleTarget == SampleTarget.CoverFill)
        {
            _coverFillColor = sampled;
            ReaderStatusText.Text = $"Sampled cover fill · {ToHex(sampled)}";
        }
        else if (_sampleTarget == SampleTarget.CoverBorder)
        {
            _coverBorderColor = sampled;
            ReaderStatusText.Text = $"Sampled cover border · {ToHex(sampled)}";
        }
        else if (_sampleTarget == SampleTarget.Pen)
        {
            _penColor = sampled;
            ReaderStatusText.Text = $"Sampled pen colour · {ToHex(sampled)}";
        }

        _sampleTarget = SampleTarget.None;
        AnnotationCanvas.Cursor = _activeTool == EditorTool.Select ? Cursors.Arrow : Cursors.Cross;
        UpdateColourButtons();
    }


    private void ClearDraftShapes()
    {
        _draftHighlight = null;
        _draftCoverShape = null;
        _draftPenLine = null;
        _draftCoverPolygon = null;
    }


    internal void HandlePageAnnotationMouseDown(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        ActivatePageViewport(viewport);
        AnnotationCanvas_MouseLeftButtonDown(viewport.MarkupCanvas, e);
    }

    internal void HandlePageAnnotationMouseMove(PdfPageViewport viewport, MouseEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        AnnotationCanvas_MouseMove(viewport.MarkupCanvas, e);
    }

    internal void HandlePageAnnotationMouseUp(PdfPageViewport viewport, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(_activePageViewport, viewport)) ActivatePageViewport(viewport);
        AnnotationCanvas_MouseLeftButtonUp(viewport.MarkupCanvas, e);
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";


    private static bool TryParseColour(string value, out Color color)
    {
        try
        {
            color = (Color)ColorConverter.ConvertFromString(value);
            return true;
        }
        catch
        {
            color = Colors.Transparent;
            return false;
        }
    }


}
