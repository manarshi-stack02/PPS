using System;
using System.IO;
using Docnet.Core;
using Docnet.Core.Models;
using Docnet.Core.Readers;

namespace PPS.PdfEngine;

/// <summary>
/// Owns an open PDFium document reader and renders pages at the requested zoom.
/// All PDFium work is serialised because the native PDFium library is not thread-safe.
/// </summary>
public sealed class PdfDocumentSession : IDisposable
{
    public const double MinimumZoom = 0.25;
    public const double MaximumZoom = 4.00;
    private const double BaseDpi = 96.0;

    private readonly object _sync = new();
    private readonly string _filePath;
    private IDocReader? _reader;
    private double _zoom = 1.0;
    private bool _disposed;

    public string FilePath => _filePath;

    public int PageCount { get; }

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

    public PdfDocumentSession(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("A PDF file path is required.", nameof(filePath));

        _filePath = Path.GetFullPath(filePath);

        if (!File.Exists(_filePath))
            throw new FileNotFoundException("The selected PDF file could not be found.", _filePath);

        _reader = CreateReader(_zoom);
        PageCount = _reader.GetPageCount();

        if (PageCount < 1)
        {
            _reader.Dispose();
            _reader = null;
            throw new InvalidDataException("The selected file does not contain any readable PDF pages.");
        }
    }

    /// <summary>
    /// Reads page dimensions without allocating a page bitmap.
    /// </summary>
    public (int Width, int Height) GetPageDimensions(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (pageNumber < 1 || pageNumber > PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageNumber));
            using var pageReader = _reader!.GetPageReader(pageNumber - 1);
            var width = pageReader.GetPageWidth();
            var height = pageReader.GetPageHeight();
            if (width < 1 || height < 1)
                throw new InvalidDataException("PDFium returned invalid page dimensions.");
            return (width, height);
        }
    }

    /// <summary>
    /// Extracts selectable text from a page using PDFium's native text API.
    /// Coordinates and OCR are handled separately from this fast path.
    /// </summary>
    public string GetPageText(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (pageNumber < 1 || pageNumber > PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageNumber));

            using var pageReader = _reader!.GetPageReader(pageNumber - 1);
            return pageReader.GetText() ?? string.Empty;
        }
    }

    /// <summary>
    /// Returns PDFium's text characters with page-relative pixel bounds at the
    /// session's current zoom. These bounds align with RenderPage().
    /// </summary>
    public IReadOnlyList<PdfTextCharacter> GetPageCharacters(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (pageNumber < 1 || pageNumber > PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageNumber));

            using var pageReader = _reader!.GetPageReader(pageNumber - 1);
            return pageReader.GetCharacters()
                .Select(character => new PdfTextCharacter(
                    character.Char,
                    character.Box.Left,
                    character.Box.Top,
                    character.Box.Right,
                    character.Box.Bottom))
                .ToArray();
        }
    }

    /// <summary>
    /// Renders a one-based page number to a 32-bit BGRA pixel buffer.
    /// </summary>
    public PdfRenderedPage RenderPage(int pageNumber)
    {
        lock (_sync)
        {
            ThrowIfDisposed();

            if (pageNumber < 1 || pageNumber > PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageNumber), $"Page must be between 1 and {PageCount}.");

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

            return new PdfRenderedPage(pageNumber, width, height, stride, pixels);
        }
    }

    /// <summary>
    /// Reopens the reader at a higher or lower render resolution for sharper zoom.
    /// </summary>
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

            var replacement = CreateReader(zoom);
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

    private IDocReader CreateReader(double zoom)
    {
        var pixelsPerPoint = (BaseDpi * zoom) / 72.0;
        return DocLib.Instance.GetDocReader(_filePath, new PageDimensions(pixelsPerPoint));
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
