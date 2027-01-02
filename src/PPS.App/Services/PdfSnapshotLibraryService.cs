using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace PPS.App.Services;

public sealed class PdfSnapshotLibraryItem
{
    public string Id { get; set; } = string.Empty;
    public string DocumentPath { get; set; } = string.Empty;
    public string DocumentName { get; set; } = string.Empty;
    public int PageNumber { get; set; }
    public string SelectionKind { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
    public string ImageFileName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }

    [JsonIgnore]
    public string FavoriteLabel => IsFavorite ? "★ FAVORITE" : string.Empty;

    [JsonIgnore]
    public string TagsLabel => string.IsNullOrWhiteSpace(Tags) ? string.Empty : $"Tags · {Tags}";

    [JsonIgnore]
    public string DisplayTitle => !string.IsNullOrWhiteSpace(Title)
        ? Title
        : $"{Path.GetFileNameWithoutExtension(DocumentName)} · Page {PageNumber}";

    [JsonIgnore]
    public string PageLabel => $"Page {PageNumber} · {SelectionKind}";

    [JsonIgnore]
    public string CreatedLabel =>
        CreatedUtc.ToLocalTime().ToString("dd MMM yyyy · hh:mm tt");

    [JsonIgnore]
    public string DimensionsLabel => $"{PixelWidth:N0} × {PixelHeight:N0} px";
}

public static class PdfSnapshotLibraryService
{
    private static readonly object Sync = new();
    private static readonly string LibraryDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Snapshots");
    private static readonly string IndexPath = Path.Combine(LibraryDirectory, "library.json");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static IReadOnlyList<PdfSnapshotLibraryItem> GetAll()
    {
        lock (Sync)
        {
            return ReadItems()
                .Where(item => IsValidItem(item) && File.Exists(GetImagePath(item)))
                .OrderByDescending(item => item.IsFavorite)
                .ThenByDescending(item => item.CreatedUtc)
                .ToArray();
        }
    }

    public static PdfSnapshotLibraryItem Save(
        BitmapSource snapshot,
        string documentPath,
        int pageNumber,
        string selectionKind)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(documentPath))
            throw new ArgumentException("A source PDF path is required.", nameof(documentPath));
        if (pageNumber < 1)
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        if (string.IsNullOrWhiteSpace(selectionKind))
            throw new ArgumentException("A selection type is required.", nameof(selectionKind));

        var fullDocumentPath = Path.GetFullPath(documentPath);
        var item = new PdfSnapshotLibraryItem
        {
            Id = Guid.NewGuid().ToString("N"),
            DocumentPath = fullDocumentPath,
            DocumentName = Path.GetFileName(fullDocumentPath),
            PageNumber = pageNumber,
            SelectionKind = selectionKind.Trim(),
            Title = $"{Path.GetFileNameWithoutExtension(fullDocumentPath)} · Page {pageNumber}",
            Notes = string.Empty,
            CreatedUtc = DateTime.UtcNow,
            PixelWidth = snapshot.PixelWidth,
            PixelHeight = snapshot.PixelHeight,
            ImageFileName = $"{Guid.NewGuid():N}.png"
        };

        lock (Sync)
        {
            Directory.CreateDirectory(LibraryDirectory);
            var imagePath = GetImagePath(item);
            var temporaryImagePath = imagePath + ".tmp";

            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(snapshot));
                using (var stream = new FileStream(
                    temporaryImagePath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None))
                {
                    encoder.Save(stream);
                }

                File.Move(temporaryImagePath, imagePath, overwrite: true);

                var items = ReadItems();
                items.Add(item);
                WriteItems(items);
                return item;
            }
            catch
            {
                if (File.Exists(temporaryImagePath))
                    File.Delete(temporaryImagePath);
                if (File.Exists(imagePath))
                    File.Delete(imagePath);
                throw;
            }
        }
    }

    public static string ResolveImagePath(PdfSnapshotLibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return GetImagePath(item);
    }

    public static void UpdateDetails(string id, string title, string notes) =>
        UpdateDetailsCore(id, title, notes, tags: null);

    public static void UpdateDetails(string id, string title, string notes, string tags) =>
        UpdateDetailsCore(id, title, notes, NormalizeTags(tags));

    private static void UpdateDetailsCore(string id, string title, string notes, string? tags)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("A snapshot ID is required.", nameof(id));

        var normalizedTitle = title?.Trim() ?? string.Empty;
        if (normalizedTitle.Length == 0)
            throw new ArgumentException("A snapshot title is required.", nameof(title));
        if (normalizedTitle.Length > 120)
            throw new ArgumentOutOfRangeException(nameof(title), "Snapshot titles cannot exceed 120 characters.");

        var normalizedNotes = notes ?? string.Empty;
        if (normalizedNotes.Length > 4000)
            throw new ArgumentOutOfRangeException(nameof(notes), "Snapshot notes cannot exceed 4,000 characters.");

        lock (Sync)
        {
            var items = ReadItems();
            var item = items.FirstOrDefault(entry =>
                string.Equals(entry.Id, id, StringComparison.Ordinal));
            if (item is null)
                throw new InvalidOperationException("The selected snapshot no longer exists in the library.");

            item.Title = normalizedTitle;
            item.Notes = normalizedNotes;
            if (tags is not null)
                item.Tags = tags;
            WriteItems(items);
        }
    }

    public static string NormalizeTags(string? tags)
    {
        var values = (tags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (values.Length > 20)
            throw new ArgumentOutOfRangeException(nameof(tags), "A snapshot can have at most 20 tags.");
        if (values.Any(tag => tag.Length > 32))
            throw new ArgumentOutOfRangeException(nameof(tags), "Each tag must be 32 characters or fewer.");

        var normalized = string.Join(", ", values);
        if (normalized.Length > 500)
            throw new ArgumentOutOfRangeException(nameof(tags), "Snapshot tags cannot exceed 500 characters.");

        return normalized;
    }

    public static void SetFavorite(string id, bool isFavorite)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("A snapshot ID is required.", nameof(id));

        lock (Sync)
        {
            var items = ReadItems();
            var item = items.FirstOrDefault(entry =>
                string.Equals(entry.Id, id, StringComparison.Ordinal));
            if (item is null)
                throw new InvalidOperationException("The selected snapshot no longer exists in the library.");

            item.IsFavorite = isFavorite;
            WriteItems(items);
        }
    }

    public static void Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("A snapshot ID is required.", nameof(id));

        lock (Sync)
        {
            var items = ReadItems();
            var item = items.FirstOrDefault(entry =>
                string.Equals(entry.Id, id, StringComparison.Ordinal));
            if (item is null)
                return;

            items.Remove(item);
            WriteItems(items);

            var imagePath = GetImagePath(item);
            if (File.Exists(imagePath))
                File.Delete(imagePath);
        }
    }

    private static List<PdfSnapshotLibraryItem> ReadItems()
    {
        if (!File.Exists(IndexPath))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<PdfSnapshotLibraryItem>>(
                File.ReadAllText(IndexPath),
                JsonOptions) ?? [];
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                "The local Snapshot Library index is damaged. Existing snapshot files have been preserved.",
                ex);
        }
    }

    private static void WriteItems(List<PdfSnapshotLibraryItem> items)
    {
        Directory.CreateDirectory(LibraryDirectory);
        var temporaryPath = IndexPath + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(items, JsonOptions);
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, IndexPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static bool IsValidItem(PdfSnapshotLibraryItem item) =>
        !string.IsNullOrWhiteSpace(item.Id) &&
        !string.IsNullOrWhiteSpace(item.DocumentName) &&
        item.PageNumber > 0 &&
        !string.IsNullOrWhiteSpace(item.ImageFileName) &&
        string.Equals(
            Path.GetFileName(item.ImageFileName),
            item.ImageFileName,
            StringComparison.Ordinal);

    private static string GetImagePath(PdfSnapshotLibraryItem item)
    {
        if (string.IsNullOrWhiteSpace(item.ImageFileName) ||
            !string.Equals(
                Path.GetFileName(item.ImageFileName),
                item.ImageFileName,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("The snapshot library contains an invalid image filename.");
        }

        return Path.Combine(LibraryDirectory, item.ImageFileName);
    }
}
