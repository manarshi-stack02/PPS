using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Docnet.Core;
using Docnet.Core.Exceptions;
using Docnet.Core.Models;
using Docnet.Core.Readers;

namespace PPS.PdfEngine;

/// <summary>
/// Owns an open PDFium document reader and renders pages at the requested zoom.
/// All PDFium work is serialised because the native PDFium library is not thread-safe.
/// </summary>
public sealed class PdfDocumentSession : IDisposable
{
    // Large-format drawings and unusually proportioned pages may need to zoom below 25% to fit the viewport.
    public const double MinimumZoom = 0.01;
    public const double MaximumZoom = 4.00;
    private const double BaseDpi = 96.0;

    private readonly object _sync = new();
    private readonly string _filePath;
    private readonly Dictionary<int, int> _pageRotations = [];
    private readonly Dictionary<int, IReadOnlyList<PdfPageLink>> _pageLinks = [];
    private PdfNavigationMetadata? _navigationMetadata;
    private IReadOnlyList<PdfFormField>? _formFields;
    private IDocReader? _reader;
    private string? _password;
    private double _zoom = 1.0;
    private double _renderDpi = BaseDpi;
    private bool _disposed;

    public string FilePath => _filePath;
    public int PageCount { get; }

    /// <summary>The PDFium raster density used for the current reader, before zoom is applied.</summary>
    public double RenderDpi
    {
        get
        {
            lock (_sync)
            {
                ThrowIfDisposed();
                return _renderDpi;
            }
        }
    }

    public double Zoom
    {
        get
        {
            lock (_sync)
            {
                ThrowIfDisposed();
                return _zoom;
            }
        }
    }

    public PdfDocumentSession(
        string filePath,
        Func<bool, string?>? requestPassword = null,
        double renderDpi = BaseDpi)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A PDF file path is required.", nameof(filePath));

        _filePath = Path.GetFullPath(filePath);
        _renderDpi = NormalizeRenderDpi(renderDpi);

        if (!File.Exists(_filePath))
            throw new FileNotFoundException("The selected PDF file could not be found.", _filePath);

        _reader = CreateReaderWithPassword(_zoom, requestPassword, out _password);
        PageCount = _reader.GetPageCount();

        if (PageCount < 1)
        {
            _reader.Dispose();
            _reader = null;
            throw new InvalidDataException("The selected file does not contain any readable PDF pages.");
        }
    }

    /// <summary>
    /// Reads source page dimensions without applying the session's display rotation
    /// when applyRotation is false. Dimensions are WPF DIPs at the current logical
    /// zoom and remain independent of the high-DPI raster density used by PDFium.
    /// </summary>
    public (int Width, int Height) GetPageDimensions(int pageNumber, bool applyRotation = true)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            using var pageReader = _reader!.GetPageReader(pageNumber - 1);
            var width = pageReader.GetPageWidth();
            var height = pageReader.GetPageHeight();

            if (width < 1 || height < 1)
                throw new InvalidDataException("PDFium returned invalid page dimensions.");

            var logicalScale = BaseDpi / _renderDpi;
            var logicalWidth = Math.Max(1, (int)Math.Round(width * logicalScale));
            var logicalHeight = Math.Max(1, (int)Math.Round(height * logicalScale));

            var rotation = GetPageRotationCore(pageNumber);
            if (applyRotation && rotation is 90 or 270)
                return (logicalHeight, logicalWidth);

            return (logicalWidth, logicalHeight);
        }
    }

    public int GetPageRotation(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);
            return GetPageRotationCore(pageNumber);
        }
    }

    /// <summary>Rotate one page by a positive (clockwise) or negative (counter-clockwise) angle.</summary>
    public int RotatePage(int pageNumber, int degrees)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            if (degrees % 90 != 0)
                throw new ArgumentOutOfRangeException(nameof(degrees), "PDF pages can only be rotated in 90-degree increments.");

            var updated = (GetPageRotationCore(pageNumber) + degrees) % 360;
            if (updated < 0)
                updated += 360;

            _pageRotations[pageNumber] = updated;
            return updated;
        }
    }

    public void SetPageRotation(int pageNumber, int degrees)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            if (degrees % 90 != 0)
                throw new ArgumentOutOfRangeException(nameof(degrees), "PDF page rotation must be a multiple of 90 degrees.");

            var normalized = degrees % 360;
            if (normalized < 0)
                normalized += 360;

            _pageRotations[pageNumber] = normalized;
        }
    }

    public int[] GetPageRotationsSnapshot()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            var rotations = new int[PageCount];
            for (var page = 1; page <= PageCount; page++)
                rotations[page - 1] = GetPageRotationCore(page);
            return rotations;
        }
    }

    public void SetPageRotationsSnapshot(IReadOnlyList<int> rotations)
    {
        ArgumentNullException.ThrowIfNull(rotations);

        lock (_sync)
        {
            ThrowIfDisposed();
            if (rotations.Count != PageCount)
                throw new ArgumentException("The rotation snapshot must contain one value per page.", nameof(rotations));

            for (var page = 1; page <= PageCount; page++)
            {
                var degrees = rotations[page - 1];
                if (degrees % 90 != 0)
                    throw new ArgumentException($"Page {page} has an invalid rotation value.", nameof(rotations));

                degrees %= 360;
                if (degrees < 0)
                    degrees += 360;

                _pageRotations[page] = degrees;
            }
        }
    }


    public PdfNavigationMetadata GetNavigationMetadata()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            return _navigationMetadata ??= PdfNavigationMetadataService.Read(_filePath, _password);
        }
    }

    public IReadOnlyList<PdfOutlineEntry> GetDocumentOutlines() =>
        GetNavigationMetadata().Outlines;

    public IReadOnlyList<PdfFormField> GetFormFields()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            return _formFields ??= PdfFormMetadataService.Read(_filePath, _password);
        }
    }

    public IReadOnlyList<PdfPageLink> GetPageLinks(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            if (_pageLinks.TryGetValue(pageNumber, out var cached))
                return cached;

            var metadata = _navigationMetadata ??= PdfNavigationMetadataService.Read(_filePath, _password);
            var links = metadata.LinksByPage.TryGetValue(pageNumber, out var found)
                ? found
                : Array.Empty<PdfPageLink>();

            _pageLinks[pageNumber] = links;
            return links;
        }
    }

    /// <summary>
    /// Searches selectable PDF text across every page using PDFium's native text API.
    /// Returned highlight regions are stored in top-left-origin PDF points and remain
    /// aligned when the viewer changes zoom.
    /// </summary>
    public IReadOnlyList<PdfTextSearchMatch> SearchText(
        string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Array.Empty<PdfTextSearchMatch>();

        query = query.Trim();
        var results = new List<PdfTextSearchMatch>();

        lock (_sync)
        {
            ThrowIfDisposed();

            for (var pageNumber = 1; pageNumber <= PageCount; pageNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using var pageReader = _reader!.GetPageReader(pageNumber - 1);
                var pageText = pageReader.GetText() ?? string.Empty;
                if (pageText.Length == 0)
                    continue;

                var characterScale = BaseDpi / _renderDpi;
                var characters = pageReader.GetCharacters()
                    .Select(character => new PdfTextCharacter(
                        character.Char,
                        (int)Math.Round(character.Box.Left * characterScale),
                        (int)Math.Round(character.Box.Top * characterScale),
                        (int)Math.Round(character.Box.Right * characterScale),
                        (int)Math.Round(character.Box.Bottom * characterScale)))
                    .ToArray();

                var searchFrom = 0;
                while (searchFrom < pageText.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var index = pageText.IndexOf(
                        query,
                        searchFrom,
                        StringComparison.OrdinalIgnoreCase);

                    if (index < 0)
                        break;

                    var regions = BuildSearchRegions(index, query.Length, characters, _zoom);
                    results.Add(new PdfTextSearchMatch(pageNumber, query, regions));

                    searchFrom = index + Math.Max(1, query.Length);
                    if (results.Count >= 10000)
                        return results;
                }
            }
        }

        return results;
    }

    /// <summary>
    /// Renders one page at a temporary zoom without changing the active viewer zoom.
    /// Used for 300-DPI area extraction while keeping the live page layout untouched.
    /// </summary>
    public PdfRenderedPage RenderPageAtZoom(
        int pageNumber,
        double zoom,
        bool applyRotation = false)
    {
        if (double.IsNaN(zoom) || double.IsInfinity(zoom))
            throw new ArgumentOutOfRangeException(nameof(zoom));

        zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);

        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            // OCR/export uses the stable 96-DPI coordinate system, independent
            // of the active monitor's UI scaling.
            using var reader = CreateReader(zoom, _password, BaseDpi);
            using var pageReader = reader.GetPageReader(pageNumber - 1);

            var width = pageReader.GetPageWidth();
            var height = pageReader.GetPageHeight();

            if (width < 1 || height < 1)
                throw new InvalidDataException("PDFium returned invalid page dimensions.");

            var pixels = pageReader.GetImage();
            if (pixels.Length == 0 || pixels.Length % height != 0)
                throw new InvalidDataException("PDFium returned an invalid page image buffer.");

            var stride = pixels.Length / height;
            if (stride < checked(width * 4))
                throw new InvalidDataException("The rendered PDF page has an invalid pixel stride.");

            var rotation = GetPageRotationCore(pageNumber);
            if (applyRotation && rotation != 0)
                return RotateRenderedPage(pageNumber, width, height, stride, pixels, rotation, width, height);

            return new PdfRenderedPage(
                pageNumber,
                width,
                height,
                stride,
                pixels,
                DisplayWidthDip: width,
                DisplayHeightDip: height);
        }
    }

    private static IReadOnlyList<PdfTextSearchRegion> BuildSearchRegions(
        int startIndex,
        int length,
        IReadOnlyList<PdfTextCharacter> characters,
        double zoom)
    {
        if (startIndex < 0 || length <= 0 || startIndex + length > characters.Count)
            return Array.Empty<PdfTextSearchRegion>();

        var selected = characters.Skip(startIndex).Take(length).ToArray();
        if (selected.Length == 0)
            return Array.Empty<PdfTextSearchRegion>();

        var rows = new List<List<PdfTextCharacter>>();
        foreach (var character in selected)
        {
            if (rows.Count == 0)
            {
                rows.Add([character]);
                continue;
            }

            var currentRow = rows[^1];
            var previous = currentRow[^1];
            var verticalDifference = Math.Abs(
                (character.Top + character.Bottom) / 2.0 -
                (previous.Top + previous.Bottom) / 2.0);

            if (verticalDifference <= Math.Max(3.0, zoom * 2.5))
                currentRow.Add(character);
            else
                rows.Add([character]);
        }

        var pointsPerPixel = 72.0 / (96.0 * zoom);
        return rows.Select(row =>
        {
            var left = row.Min(character => character.Left);
            var top = row.Min(character => character.Top);
            var right = row.Max(character => character.Right);
            var bottom = row.Max(character => character.Bottom);

            return new PdfTextSearchRegion(
                left * pointsPerPixel,
                top * pointsPerPixel,
                Math.Max(1, right - left) * pointsPerPixel,
                Math.Max(1, bottom - top) * pointsPerPixel);
        }).ToArray();
    }

    /// <summary>
    /// Extracts selectable text from a page using PDFium's native text API.
    /// Character coordinates remain in the unrotated page coordinate system;
    /// the viewer rotates the page image and annotation layers together.
    /// </summary>
    public string GetPageText(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            using var pageReader = _reader!.GetPageReader(pageNumber - 1);
            return pageReader.GetText() ?? string.Empty;
        }
    }

    /// <summary>
    /// Returns PDFium's text characters with page-relative pixel bounds at the
    /// session's current zoom. Coordinates are unrotated and align with the raw render.
    /// </summary>
    public IReadOnlyList<PdfTextCharacter> GetPageCharacters(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            using var pageReader = _reader!.GetPageReader(pageNumber - 1);
            var logicalScale = BaseDpi / _renderDpi;
            return pageReader.GetCharacters()
                .Select(character => new PdfTextCharacter(
                    character.Char,
                    (int)Math.Round(character.Box.Left * logicalScale),
                    (int)Math.Round(character.Box.Top * logicalScale),
                    (int)Math.Round(character.Box.Right * logicalScale),
                    (int)Math.Round(character.Box.Bottom * logicalScale)))
                .ToArray();
        }
    }

    /// <summary>
    /// Renders a one-based page number to a 32-bit BGRA pixel buffer.
    /// The viewer requests raw pixels and applies a WPF transform to the full
    /// page layer so annotation coordinates remain in native page space.
    /// Print/export callers can request a physically rotated bitmap.
    /// </summary>
    public PdfRenderedPage RenderPage(int pageNumber, bool applyRotation = false)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ValidatePageNumber(pageNumber);

            using var pageReader = _reader!.GetPageReader(pageNumber - 1);

            var width = pageReader.GetPageWidth();
            var height = pageReader.GetPageHeight();

            if (width < 1 || height < 1)
                throw new InvalidDataException("PDFium returned invalid page dimensions.");

            var pixels = pageReader.GetImage();
            if (pixels.Length == 0 || pixels.Length % height != 0)
                throw new InvalidDataException("PDFium returned an invalid page image buffer.");

            var stride = pixels.Length / height;
            if (stride < checked(width * 4))
                throw new InvalidDataException("The rendered PDF page has an invalid pixel stride.");

            var logicalScale = BaseDpi / _renderDpi;
            var rotation = GetPageRotationCore(pageNumber);
            if (applyRotation && rotation != 0)
            {
                return RotateRenderedPage(
                    pageNumber,
                    width,
                    height,
                    stride,
                    pixels,
                    rotation,
                    width * logicalScale,
                    height * logicalScale);
            }

            return new PdfRenderedPage(
                pageNumber,
                width,
                height,
                stride,
                pixels,
                DisplayWidthDip: width * logicalScale,
                DisplayHeightDip: height * logicalScale);
        }
    }

    /// <summary>
    /// Writes visual markup into a PDF using the password accepted for this session.
    /// </summary>
    public void SaveWithMarkups(
        string outputPath,
        IReadOnlyCollection<PdfMarkup> markups,
        IReadOnlyDictionary<string, string>? formValues = null)
    {
        ArgumentNullException.ThrowIfNull(markups);

        lock (_sync)
        {
            ThrowIfDisposed();
            PdfMarkupWriter.SaveWithMarkups(_filePath, outputPath, markups, _password, formValues);
        }
    }

    /// <summary>
    /// Creates a new PDF copy with invisible, selectable OCR text layered over
    /// the supplied scanned pages. The source document is never overwritten.
    /// </summary>
    public void SaveSearchableCopy(
        string outputPath,
        IReadOnlyCollection<PdfSearchablePageText> searchablePages)
    {
        ArgumentNullException.ThrowIfNull(searchablePages);

        lock (_sync)
        {
            ThrowIfDisposed();
            PdfSearchablePdfWriter.SaveCopy(
                _filePath,
                outputPath,
                searchablePages,
                _password);
        }
    }

    /// <summary>
    /// Reopens PDFium at a new raster density while preserving logical page size and zoom.
    /// This is used when the top-level WPF window moves between monitors.
    /// </summary>
    public void SetRenderDpi(double renderDpi)
    {
        renderDpi = NormalizeRenderDpi(renderDpi);

        lock (_sync)
        {
            ThrowIfDisposed();

            if (Math.Abs(_renderDpi - renderDpi) < 0.5)
                return;

            var replacement = CreateReader(_zoom, _password, renderDpi);
            var replacementPageCount = replacement.GetPageCount();
            if (replacementPageCount != PageCount)
            {
                replacement.Dispose();
                throw new InvalidDataException("The PDF page count changed while changing display DPI.");
            }

            var previous = _reader;
            _reader = replacement;
            _renderDpi = renderDpi;
            previous?.Dispose();
        }
    }

    /// <summary>Reopens the reader at a higher or lower render resolution for sharper zoom.</summary>
    public void SetZoom(double zoom)
    {
        if (double.IsNaN(zoom) || double.IsInfinity(zoom))
            throw new ArgumentOutOfRangeException(nameof(zoom));

        zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);

        lock (_sync)
        {
            ThrowIfDisposed();

            if (Math.Abs(_zoom - zoom) < 0.001)
                return;

            var replacement = CreateReader(zoom, _password);
            var replacementPageCount = replacement.GetPageCount();

            if (replacementPageCount != PageCount)
            {
                replacement.Dispose();
                throw new InvalidDataException("The PDF page count changed while changing zoom.");
            }

            var previous = _reader;
            _reader = replacement;
            _zoom = zoom;
            previous?.Dispose();
        }
    }

    private IDocReader CreateReaderWithPassword(
        double zoom,
        Func<bool, string?>? requestPassword,
        out string? acceptedPassword)
    {
        acceptedPassword = null;
        var passwordWasRejected = false;

        while (true)
        {
            try
            {
                return CreateReader(zoom, acceptedPassword);
            }
            catch (DocnetLoadDocumentException ex) when (ex.ErrorCode == 4)
            {
                if (requestPassword == null)
                    throw;

                var suppliedPassword = requestPassword(passwordWasRejected);
                if (suppliedPassword == null)
                    throw new OperationCanceledException("Opening the password-protected PDF was cancelled.");

                acceptedPassword = suppliedPassword;
                passwordWasRejected = true;
            }
        }
    }

    private IDocReader CreateReader(double zoom, string? password, double? renderDpi = null)
    {
        var pixelsPerPoint = ((renderDpi ?? _renderDpi) * zoom) / 72.0;
        var dimensions = new PageDimensions(pixelsPerPoint);

        return password is null
            ? DocLib.Instance.GetDocReader(_filePath, dimensions)
            : DocLib.Instance.GetDocReader(_filePath, password, dimensions);
    }

    private int GetPageRotationCore(int pageNumber) =>
        _pageRotations.TryGetValue(pageNumber, out var rotation) ? rotation : 0;

    private void ValidatePageNumber(int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > PageCount)
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
    }

    private static PdfRenderedPage RotateRenderedPage(
        int pageNumber,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        byte[] sourcePixels,
        int rotation,
        double sourceDisplayWidthDip,
        double sourceDisplayHeightDip)
    {
        var swapsDimensions = rotation is 90 or 270;
        var targetWidth = swapsDimensions ? sourceHeight : sourceWidth;
        var targetHeight = swapsDimensions ? sourceWidth : sourceHeight;
        var targetStride = checked(targetWidth * 4);
        var targetPixels = new byte[checked(targetStride * targetHeight)];

        for (var y = 0; y < sourceHeight; y++)
        {
            for (var x = 0; x < sourceWidth; x++)
            {
                int targetX;
                int targetY;

                switch (rotation)
                {
                    case 90:
                        targetX = sourceHeight - 1 - y;
                        targetY = x;
                        break;
                    case 180:
                        targetX = sourceWidth - 1 - x;
                        targetY = sourceHeight - 1 - y;
                        break;
                    case 270:
                        targetX = y;
                        targetY = sourceWidth - 1 - x;
                        break;
                    default:
                        targetX = x;
                        targetY = y;
                        break;
                }

                var sourceOffset = checked(y * sourceStride + x * 4);
                var targetOffset = checked(targetY * targetStride + targetX * 4);
                Buffer.BlockCopy(sourcePixels, sourceOffset, targetPixels, targetOffset, 4);
            }
        }

        return new PdfRenderedPage(
            pageNumber,
            targetWidth,
            targetHeight,
            targetStride,
            targetPixels,
            DisplayWidthDip: swapsDimensions ? sourceDisplayHeightDip : sourceDisplayWidthDip,
            DisplayHeightDip: swapsDimensions ? sourceDisplayWidthDip : sourceDisplayHeightDip);
    }

    private static double NormalizeRenderDpi(double renderDpi)
    {
        if (double.IsNaN(renderDpi) || double.IsInfinity(renderDpi) || renderDpi < BaseDpi)
            throw new ArgumentOutOfRangeException(nameof(renderDpi), "Render DPI must be a finite value of at least 96.");

        return Math.Clamp(renderDpi, BaseDpi, 384.0);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _reader?.Dispose();
            _reader = null;
            _disposed = true;
        }

        GC.SuppressFinalize(this);
    }
}
