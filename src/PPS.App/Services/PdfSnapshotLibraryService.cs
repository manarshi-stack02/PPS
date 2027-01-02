using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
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
    public bool IsImageMissing { get; set; }

    [JsonIgnore]
    public bool IsImageDamaged { get; set; }

    [JsonIgnore]
    public bool NeedsRepair => IsImageMissing || IsImageDamaged;

    [JsonIgnore]
    public string ImageHealthLabel => IsImageMissing
        ? "IMAGE MISSING · RESTORE BACKUP"
        : IsImageDamaged
            ? "IMAGE DAMAGED · RESTORE BACKUP"
            : string.Empty;

    // Retains the original capture identity across backup/restore cycles.
    // Existing library entries without this value use their Id as the origin.
    public string? OriginId { get; set; }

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

public sealed record PdfSnapshotImportResult(int ImportedCount, int RepairedCount, int SkippedCount);

public sealed record PdfSnapshotArchivePreview(
    int SchemaVersion,
    int SnapshotCount,
    int NewCount,
    int RepairedCount,
    int SkippedCount,
    long ArchiveBytes,
    long ImageBytes,
    bool ChecksumsVerified,
    bool PngImagesValidated);

public sealed record PdfSnapshotStorageInfo(
    int SavedSnapshotCount,
    int HealthyImageCount,
    int MissingImageCount,
    int DamagedImageCount,
    int ImageFileCount,
    long ImageBytes,
    int OrphanedImageCount,
    long OrphanedImageBytes,
    IReadOnlyList<string> MissingSnapshotIds,
    IReadOnlyList<string> DamagedSnapshotIds);

public sealed record PdfSnapshotCleanupResult(int DeletedImageCount, long FreedBytes);

public static class PdfSnapshotLibraryService
{
    private static readonly object Sync = new();
    private static readonly string LibraryDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PPS",
        "Snapshots");
    private static readonly string IndexPath = Path.Combine(LibraryDirectory, "library.json");
    private const string ArchiveManifestName = "manifest.json";
    private const long MaximumArchiveBytes = 2L * 1024 * 1024 * 1024;
    private const long MaximumExpandedArchiveBytes = 2L * 1024 * 1024 * 1024;
    private const long MaximumImageBytes = 100L * 1024 * 1024;
    private const long MaximumManifestBytes = 64L * 1024 * 1024;
    private const int MaximumArchiveItems = 10000;
    private const long MaximumImagePixels = 100_000_000;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private sealed class SnapshotArchiveManifest
    {
        public SnapshotArchiveManifest() { }
        public int SchemaVersion { get; set; } = 1;
        public List<PdfSnapshotLibraryItem> Items { get; set; } = [];
        public Dictionary<string, string> ImageSha256 { get; set; } = new(StringComparer.Ordinal);
    }

    public static IReadOnlyList<PdfSnapshotLibraryItem> GetAll()
    {
        lock (Sync)
        {
            return ReadItems()
                .Where(IsValidItem)
                .Select(item =>
                {
                    item.IsImageMissing = !File.Exists(GetImagePath(item));
                    return item;
                })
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

    public static int ExportArchive(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath))
            throw new ArgumentException("A backup file path is required.", nameof(archivePath));

        var fullArchivePath = Path.GetFullPath(archivePath);
        var archiveDirectory = Path.GetDirectoryName(fullArchivePath);
        if (string.IsNullOrWhiteSpace(archiveDirectory))
            throw new InvalidOperationException("The backup destination is not valid.");

        lock (Sync)
        {
            var items = ReadItems()
                .Where(item => IsValidItem(item) && File.Exists(GetImagePath(item)))
                .OrderByDescending(item => item.IsFavorite)
                .ThenByDescending(item => item.CreatedUtc)
                .ToList();

            if (items.Count == 0)
                throw new InvalidOperationException("There are no saved snapshots to back up.");

            if (items.Count > MaximumArchiveItems)
                throw new InvalidOperationException($"The Snapshot Library exceeds the {MaximumArchiveItems:N0}-item backup limit.");

            // Use the root capture ID in every subsequent backup, even when this
            // local record was previously imported and assigned a new local ID.
            foreach (var item in items)
                item.OriginId = GetOriginId(item);

            long expandedBytes = 0;
            var imageHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                var imagePath = GetImagePath(item);
                var imageLength = new FileInfo(imagePath).Length;
                if (imageLength <= 0 || imageLength > MaximumImageBytes)
                    throw new InvalidDataException("A snapshot image is empty or exceeds the 100 MB per-image backup limit.");

                expandedBytes = checked(expandedBytes + imageLength);
                if (expandedBytes > MaximumExpandedArchiveBytes)
                    throw new InvalidDataException("The Snapshot Library exceeds the 2 GB expanded backup limit.");

                using var imageStream = new FileStream(
                    imagePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                imageHashes.Add(item.ImageFileName, Convert.ToHexString(SHA256.HashData(imageStream)));
            }

            Directory.CreateDirectory(archiveDirectory);
            var temporaryPath = fullArchivePath + ".tmp";

            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);

                using (var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None))
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: false))
                {
                    var manifestEntry = archive.CreateEntry(ArchiveManifestName, CompressionLevel.Optimal);
                    using (var manifestStream = manifestEntry.Open())
                    {
                        JsonSerializer.Serialize(
                            manifestStream,
                            new SnapshotArchiveManifest
                            {
                                SchemaVersion = 2,
                                Items = items,
                                ImageSha256 = imageHashes
                            },
                            JsonOptions);
                    }

                    foreach (var item in items)
                    {
                        var imagePath = GetImagePath(item);
                        var imageEntry = archive.CreateEntry(
                            $"images/{item.ImageFileName}",
                            CompressionLevel.Optimal);

                        using var source = new FileStream(
                            imagePath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.Read);
                        using var destination = imageEntry.Open();
                        var copiedHash = CopyWithLimitAndHash(source, destination, MaximumImageBytes);
                        if (!string.Equals(
                            copiedHash,
                            imageHashes[item.ImageFileName],
                            StringComparison.OrdinalIgnoreCase))
                        {
                            throw new IOException(
                                "A snapshot image changed while the backup was being created. Please retry the backup.");
                        }
                    }
                }

                var archiveInfo = new FileInfo(temporaryPath);
                if (archiveInfo.Length > MaximumArchiveBytes)
                    throw new InvalidDataException("The backup archive exceeds the 2 GB size limit.");

                File.Move(temporaryPath, fullArchivePath, overwrite: true);
                return items.Count;
            }
            catch
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
                throw;
            }
        }
    }

    public static PdfSnapshotArchivePreview InspectArchive(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath))
            throw new ArgumentException("A backup file path is required.", nameof(archivePath));

        var fullArchivePath = Path.GetFullPath(archivePath);
        if (!File.Exists(fullArchivePath))
            throw new FileNotFoundException("The selected Snapshot Library backup was not found.", fullArchivePath);

        var archiveInfo = new FileInfo(fullArchivePath);
        if (archiveInfo.Length <= 0 || archiveInfo.Length > MaximumArchiveBytes)
            throw new InvalidDataException("The selected backup is empty or exceeds the 2 GB size limit.");

        int schemaVersion;
        long imageBytes = 0;
        var archiveOriginIds = new HashSet<string>(StringComparer.Ordinal);

        using (var input = new FileStream(
            fullArchivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read))
        using (var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false))
        {
            if (archive.Entries.Count < 2 ||
                archive.Entries.Count > MaximumArchiveItems + 1)
            {
                throw new InvalidDataException("The backup contains an invalid number of entries.");
            }

            var manifestEntries = archive.Entries
                .Where(entry => string.Equals(entry.FullName, ArchiveManifestName, StringComparison.Ordinal))
                .ToArray();
            if (manifestEntries.Length != 1)
                throw new InvalidDataException("The backup does not contain exactly one valid manifest.");

            var manifestEntry = manifestEntries[0];
            if (manifestEntry.Length <= 0 || manifestEntry.Length > MaximumManifestBytes)
                throw new InvalidDataException("The backup manifest is empty or too large.");

            SnapshotArchiveManifest? manifest;
            using (var manifestStream = manifestEntry.Open())
            {
                manifest = JsonSerializer.Deserialize<SnapshotArchiveManifest>(
                    manifestStream,
                    JsonOptions);
            }

            if (manifest is null || manifest.SchemaVersion is not (1 or 2) || manifest.Items is null)
                throw new InvalidDataException("The backup manifest version is not supported.");

            if (manifest.Items.Count == 0 || manifest.Items.Count > MaximumArchiveItems)
                throw new InvalidDataException("The backup does not contain a supported number of snapshots.");

            schemaVersion = manifest.SchemaVersion;

            var imageEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                if (ReferenceEquals(entry, manifestEntry))
                    continue;

                if (!entry.FullName.StartsWith("images/", StringComparison.Ordinal))
                    throw new InvalidDataException("The backup contains an unsupported archive entry.");

                var imageFileName = entry.FullName["images/".Length..];
                if (string.IsNullOrWhiteSpace(imageFileName) ||
                    imageFileName.Contains('/') ||
                    imageFileName.Contains('\\') ||
                    !string.Equals(Path.GetFileName(imageFileName), imageFileName, StringComparison.Ordinal) ||
                    !imageFileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The backup contains an unsafe image entry path.");
                }

                if (!imageEntries.TryAdd(imageFileName, entry))
                    throw new InvalidDataException("The backup contains duplicate image entries.");
            }

            if (imageEntries.Count != manifest.Items.Count)
                throw new InvalidDataException("The backup manifest and image entries do not match.");

            if (manifest.SchemaVersion >= 2)
            {
                var hashes = manifest.ImageSha256;
                if (hashes is null ||
                    hashes.Count != imageEntries.Count ||
                    imageEntries.Keys.Any(name =>
                        !hashes.TryGetValue(name, out var hash) || !IsValidSha256(hash)))
                {
                    throw new InvalidDataException(
                        "The backup manifest contains missing or invalid SHA-256 image checksums.");
                }
            }

            long expandedBytes = manifestEntry.Length;
            var referencedImages = new HashSet<string>(StringComparer.Ordinal);

            foreach (var sourceItem in manifest.Items)
            {
                if (sourceItem is null || !IsValidItem(sourceItem))
                    throw new InvalidDataException("The backup contains invalid snapshot metadata.");

                if (sourceItem.Title?.Length > 120 ||
                    sourceItem.Notes?.Length > 4000 ||
                    string.IsNullOrWhiteSpace(sourceItem.DocumentName) ||
                    string.IsNullOrWhiteSpace(sourceItem.SelectionKind))
                {
                    throw new InvalidDataException("The backup contains snapshot metadata outside supported limits.");
                }

                var originId = GetOriginId(sourceItem);
                if (originId.Length > 128 ||
                    originId.Any(char.IsControl) ||
                    !archiveOriginIds.Add(originId))
                {
                    throw new InvalidDataException(
                        "The backup contains an invalid or duplicate original snapshot identity.");
                }

                _ = NormalizeTags(sourceItem.Tags);

                var imageName = sourceItem.ImageFileName;
                if (!referencedImages.Add(imageName) ||
                    !imageEntries.TryGetValue(imageName, out var imageEntry))
                {
                    throw new InvalidDataException("The backup is missing a referenced snapshot image.");
                }

                if (imageEntry.Length <= 0 || imageEntry.Length > MaximumImageBytes)
                    throw new InvalidDataException("A snapshot image is empty or exceeds the 100 MB per-image limit.");

                expandedBytes = checked(expandedBytes + imageEntry.Length);
                imageBytes = checked(imageBytes + imageEntry.Length);
                if (expandedBytes > MaximumExpandedArchiveBytes)
                    throw new InvalidDataException("The backup expands beyond the 2 GB safety limit.");

                // Validate the complete image payload before describing this backup as restorable.
                // Use one bounded temporary file at a time, outside the local Snapshot Library.
                var validationPath = Path.Combine(
                    Path.GetTempPath(),
                    "pps-snapshot-preview-" + Guid.NewGuid().ToString("N") + ".png");

                try
                {
                    string actualHash;
                    using (var imageInput = imageEntry.Open())
                    using (var imageOutput = new FileStream(
                        validationPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None))
                    {
                        actualHash = CopyWithLimitAndHash(
                            imageInput,
                            imageOutput,
                            MaximumImageBytes);
                    }

                    if (manifest.SchemaVersion >= 2 &&
                        !string.Equals(
                            actualHash,
                            manifest.ImageSha256[imageName],
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"Snapshot image '{imageName}' failed its SHA-256 integrity check.");
                    }

                    _ = ReadPngDimensions(validationPath);
                }
                finally
                {
                    if (File.Exists(validationPath))
                        File.Delete(validationPath);
                }
            }

            if (referencedImages.Count != imageEntries.Count)
                throw new InvalidDataException("The backup contains unreferenced image entries.");
        }

        int newCount = 0;
        int repairedCount = 0;
        int skippedCount = 0;

        lock (Sync)
        {
            var existingItemsByOriginId = ReadItems()
                .GroupBy(GetOriginId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            foreach (var originId in archiveOriginIds)
            {
                if (!existingItemsByOriginId.TryGetValue(originId, out var existingItem))
                {
                    newCount++;
                    continue;
                }

                if (!IsUsableLibraryImage(GetImagePath(existingItem)))
                    repairedCount++;
                else
                    skippedCount++;
            }
        }

        return new PdfSnapshotArchivePreview(
            schemaVersion,
            archiveOriginIds.Count,
            newCount,
            repairedCount,
            skippedCount,
            archiveInfo.Length,
            imageBytes,
            schemaVersion >= 2,
            PngImagesValidated: true);
    }

    public static PdfSnapshotImportResult ImportArchive(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath))
            throw new ArgumentException("A backup file path is required.", nameof(archivePath));

        var fullArchivePath = Path.GetFullPath(archivePath);
        if (!File.Exists(fullArchivePath))
            throw new FileNotFoundException("The selected Snapshot Library backup was not found.", fullArchivePath);

        var archiveInfo = new FileInfo(fullArchivePath);
        if (archiveInfo.Length <= 0 || archiveInfo.Length > MaximumArchiveBytes)
            throw new InvalidDataException("The selected backup is empty or exceeds the 2 GB size limit.");

        var stagingDirectory = Path.Combine(
            LibraryDirectory,
            ".restore-" + Guid.NewGuid().ToString("N"));
        var stagedItems = new List<(PdfSnapshotLibraryItem Item, string StagedImagePath)>();
        var archiveOriginIds = new HashSet<string>(StringComparer.Ordinal);
        var importedCount = 0;
        var repairedCount = 0;
        var skippedCount = 0;

        try
        {
            using (var input = new FileStream(
                fullArchivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read))
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false))
            {
                if (archive.Entries.Count < 2 ||
                    archive.Entries.Count > MaximumArchiveItems + 1)
                {
                    throw new InvalidDataException("The backup contains an invalid number of entries.");
                }

                var manifestEntries = archive.Entries
                    .Where(entry => string.Equals(entry.FullName, ArchiveManifestName, StringComparison.Ordinal))
                    .ToArray();
                if (manifestEntries.Length != 1)
                    throw new InvalidDataException("The backup does not contain exactly one valid manifest.");

                var manifestEntry = manifestEntries[0];
                if (manifestEntry.Length <= 0 || manifestEntry.Length > MaximumManifestBytes)
                    throw new InvalidDataException("The backup manifest is empty or too large.");

                SnapshotArchiveManifest? manifest;
                using (var manifestStream = manifestEntry.Open())
                {
                    manifest = JsonSerializer.Deserialize<SnapshotArchiveManifest>(
                        manifestStream,
                        JsonOptions);
                }

                if (manifest is null || manifest.SchemaVersion is not (1 or 2) || manifest.Items is null)
                    throw new InvalidDataException("The backup manifest version is not supported.");

                if (manifest.Items.Count == 0 || manifest.Items.Count > MaximumArchiveItems)
                    throw new InvalidDataException("The backup does not contain a supported number of snapshots.");

                var imageEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                foreach (var entry in archive.Entries)
                {
                    if (ReferenceEquals(entry, manifestEntry))
                        continue;

                    if (!entry.FullName.StartsWith("images/", StringComparison.Ordinal))
                        throw new InvalidDataException("The backup contains an unsupported archive entry.");

                    var imageFileName = entry.FullName["images/".Length..];
                    if (string.IsNullOrWhiteSpace(imageFileName) ||
                        imageFileName.Contains('/') ||
                        imageFileName.Contains('\\') ||
                        !string.Equals(Path.GetFileName(imageFileName), imageFileName, StringComparison.Ordinal) ||
                        !imageFileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("The backup contains an unsafe image entry path.");
                    }

                    if (!imageEntries.TryAdd(imageFileName, entry))
                        throw new InvalidDataException("The backup contains duplicate image entries.");
                }

                if (imageEntries.Count != manifest.Items.Count)
                    throw new InvalidDataException("The backup manifest and image entries do not match.");

                if (manifest.SchemaVersion >= 2)
                {
                    var hashes = manifest.ImageSha256;
                    if (hashes is null ||
                        hashes.Count != imageEntries.Count ||
                        imageEntries.Keys.Any(name =>
                            !hashes.TryGetValue(name, out var hash) || !IsValidSha256(hash)))
                    {
                        throw new InvalidDataException(
                            "The backup manifest contains missing or invalid SHA-256 image checksums.");
                    }
                }

                long expandedBytes = manifestEntry.Length;
                var referencedImages = new HashSet<string>(StringComparer.Ordinal);
                Directory.CreateDirectory(stagingDirectory);

                foreach (var sourceItem in manifest.Items)
                {
                    if (sourceItem is null || !IsValidItem(sourceItem))
                        throw new InvalidDataException("The backup contains invalid snapshot metadata.");

                    if (sourceItem.Title?.Length > 120 ||
                        sourceItem.Notes?.Length > 4000 ||
                        string.IsNullOrWhiteSpace(sourceItem.DocumentName) ||
                        string.IsNullOrWhiteSpace(sourceItem.SelectionKind))
                    {
                        throw new InvalidDataException("The backup contains snapshot metadata outside supported limits.");
                    }

                    var originId = GetOriginId(sourceItem);
                    if (originId.Length > 128 ||
                        originId.Any(char.IsControl) ||
                        !archiveOriginIds.Add(originId))
                    {
                        throw new InvalidDataException(
                            "The backup contains an invalid or duplicate original snapshot identity.");
                    }

                    var originalImageName = sourceItem.ImageFileName;
                    if (!referencedImages.Add(originalImageName) ||
                        !imageEntries.TryGetValue(originalImageName, out var imageEntry))
                    {
                        throw new InvalidDataException("The backup is missing a referenced snapshot image.");
                    }

                    if (imageEntry.Length <= 0 || imageEntry.Length > MaximumImageBytes)
                        throw new InvalidDataException("A snapshot image is empty or exceeds the 100 MB per-image limit.");

                    expandedBytes = checked(expandedBytes + imageEntry.Length);
                    if (expandedBytes > MaximumExpandedArchiveBytes)
                        throw new InvalidDataException("The backup expands beyond the 2 GB safety limit.");

                    var stagedImagePath = Path.Combine(
                        stagingDirectory,
                        Guid.NewGuid().ToString("N") + ".png");

                    using (var imageInput = imageEntry.Open())
                    using (var imageOutput = new FileStream(
                        stagedImagePath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None))
                    {
                        var actualHash = CopyWithLimitAndHash(
                            imageInput,
                            imageOutput,
                            MaximumImageBytes);

                        if (manifest.SchemaVersion >= 2 &&
                            !string.Equals(
                                actualHash,
                                manifest.ImageSha256[originalImageName],
                                StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException(
                                $"Snapshot image '{originalImageName}' failed its SHA-256 integrity check.");
                        }
                    }

                    var (pixelWidth, pixelHeight) = ReadPngDimensions(stagedImagePath);

                    var importedItem = new PdfSnapshotLibraryItem
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        OriginId = originId,
                        DocumentPath = sourceItem.DocumentPath ?? string.Empty,
                        DocumentName = sourceItem.DocumentName,
                        PageNumber = sourceItem.PageNumber,
                        SelectionKind = sourceItem.SelectionKind,
                        CreatedUtc = sourceItem.CreatedUtc,
                        PixelWidth = pixelWidth,
                        PixelHeight = pixelHeight,
                        ImageFileName = Guid.NewGuid().ToString("N") + ".png",
                        Title = sourceItem.Title ?? string.Empty,
                        Notes = sourceItem.Notes ?? string.Empty,
                        Tags = NormalizeTags(sourceItem.Tags),
                        IsFavorite = sourceItem.IsFavorite
                    };

                    stagedItems.Add((importedItem, stagedImagePath));
                }

                if (referencedImages.Count != imageEntries.Count)
                    throw new InvalidDataException("The backup contains unreferenced image entries.");
            }

            lock (Sync)
            {
                var currentItems = ReadItems();
                var existingItemsByOriginId = currentItems
                    .GroupBy(GetOriginId, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
                var itemsToImport = new List<(PdfSnapshotLibraryItem Item, string StagedImagePath)>();
                var itemsToRepair = new List<(PdfSnapshotLibraryItem ExistingItem, string StagedImagePath)>();

                foreach (var staged in stagedItems)
                {
                    var originId = GetOriginId(staged.Item);
                    if (!existingItemsByOriginId.TryGetValue(originId, out var existingItem))
                    {
                        itemsToImport.Add(staged);
                        continue;
                    }

                    // Keep the existing library record and its local title, notes,
                    // tags and favorite state. Restore only the missing PNG.
                    var existingImagePath = GetImagePath(existingItem);
                    if (!IsUsableLibraryImage(existingImagePath))
                        itemsToRepair.Add((existingItem, staged.StagedImagePath));
                }

                skippedCount = stagedItems.Count - itemsToImport.Count - itemsToRepair.Count;
                var committedImagePaths = new List<string>();
                var replacedImages = new List<(string OriginalPath, string BackupPath)>();

                try
                {
                    if (itemsToImport.Count > 0 || itemsToRepair.Count > 0)
                    {
                        Directory.CreateDirectory(LibraryDirectory);

                        foreach (var repair in itemsToRepair)
                        {
                            var existingImagePath = GetImagePath(repair.ExistingItem);
                            var previousImagePath = Path.Combine(
                                stagingDirectory,
                                "previous-" + Guid.NewGuid().ToString("N") + ".png");

                            // Move the old file into the restore staging folder first.
                            // This preserves it for rollback until the replacement is committed.
                            File.Move(existingImagePath, previousImagePath);
                            replacedImages.Add((existingImagePath, previousImagePath));

                            File.Move(repair.StagedImagePath, existingImagePath);
                            committedImagePaths.Add(existingImagePath);
                        }

                        foreach (var staged in itemsToImport)
                        {
                            var finalImagePath = GetImagePath(staged.Item);
                            File.Move(staged.StagedImagePath, finalImagePath);
                            committedImagePaths.Add(finalImagePath);
                            currentItems.Add(staged.Item);
                        }

                        if (itemsToImport.Count > 0)
                            WriteItems(currentItems);
                    }

                    importedCount = itemsToImport.Count;
                    repairedCount = itemsToRepair.Count;
                }
                catch
                {
                    foreach (var imagePath in committedImagePaths)
                    {
                        if (File.Exists(imagePath))
                            File.Delete(imagePath);
                    }

                    foreach (var replacement in replacedImages.AsEnumerable().Reverse())
                    {
                        if (File.Exists(replacement.OriginalPath))
                            File.Delete(replacement.OriginalPath);

                        if (File.Exists(replacement.BackupPath))
                            File.Move(replacement.BackupPath, replacement.OriginalPath);
                    }

                    throw;
                }
            }

            return new PdfSnapshotImportResult(importedCount, repairedCount, skippedCount);
        }
        finally
        {
            if (Directory.Exists(stagingDirectory))
                Directory.Delete(stagingDirectory, recursive: true);
        }
    }

    private static string GetOriginId(PdfSnapshotLibraryItem item) =>
        !string.IsNullOrWhiteSpace(item.OriginId) ? item.OriginId : item.Id;

    private static (int PixelWidth, int PixelHeight) ReadPngDimensions(string imagePath)
    {
        try
        {
            using var imageStream = new FileStream(
                imagePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

            var decoder = new PngBitmapDecoder(
                imageStream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count != 1)
                throw new InvalidDataException("A backup image is not a single-frame PNG.");

            var frame = decoder.Frames[0];
            var pixelWidth = frame.PixelWidth;
            var pixelHeight = frame.PixelHeight;
            if (pixelWidth <= 0 || pixelHeight <= 0 ||
                (long)pixelWidth * pixelHeight > MaximumImagePixels)
            {
                throw new InvalidDataException("A backup image has unsupported dimensions.");
            }

            return (pixelWidth, pixelHeight);
        }
        catch (Exception ex) when (
            ex is FileFormatException or
                InvalidDataException or
                EndOfStreamException or
                NotSupportedException or
                ArgumentException)
        {
            throw new InvalidDataException(
                "A backup image is not a valid readable PNG or has unsupported dimensions.",
                ex);
        }
    }

    private static bool IsUsableLibraryImage(string imagePath)
    {
        if (!File.Exists(imagePath))
            return false;

        var fileLength = new FileInfo(imagePath).Length;
        if (fileLength <= 0 || fileLength > MaximumImageBytes)
            return false;

        try
        {
            using var imageStream = new FileStream(
                imagePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

            var decoder = new PngBitmapDecoder(
                imageStream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count != 1)
                return false;

            var frame = decoder.Frames[0];
            return frame.PixelWidth > 0 &&
                   frame.PixelHeight > 0 &&
                   (long)frame.PixelWidth * frame.PixelHeight <= MaximumImagePixels;
        }
        catch (Exception ex) when (
            ex is FileFormatException or
                InvalidDataException or
                EndOfStreamException or
                NotSupportedException or
                ArgumentException)
        {
            // A damaged or unsupported PNG can be safely replaced from a
            // checksum-verified backup. Access and sharing failures still surface.
            return false;
        }
    }

    private static string CopyWithLimitAndHash(
        Stream source,
        Stream destination,
        long maximumBytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long copied = 0;
        int bytesRead;

        while ((bytesRead = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            copied = checked(copied + bytesRead);
            if (copied > maximumBytes)
                throw new InvalidDataException("A backup entry exceeds its permitted size.");

            hash.AppendData(buffer, 0, bytesRead);
            destination.Write(buffer, 0, bytesRead);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsValidSha256(string? value) =>
        value is { Length: 64 } &&
        value.All(character =>
            character is >= '0' and <= '9' or
                >= 'a' and <= 'f' or
                >= 'A' and <= 'F');

    public static PdfSnapshotStorageInfo GetStorageInfo()
    {
        lock (Sync)
        {
            var items = ReadItems()
                .Where(IsValidItem)
                .ToArray();
            var referencedImages = GetReferencedImageNames(items);

            var healthyImageCount = 0;
            var missingImageCount = 0;
            var damagedImageCount = 0;
            var missingSnapshotIds = new List<string>();
            var damagedSnapshotIds = new List<string>();

            foreach (var item in items)
            {
                var imagePath = GetImagePath(item);
                if (!File.Exists(imagePath))
                {
                    missingImageCount++;
                    missingSnapshotIds.Add(item.Id);
                }
                else if (IsUsableLibraryImage(imagePath))
                {
                    healthyImageCount++;
                }
                else
                {
                    damagedImageCount++;
                    damagedSnapshotIds.Add(item.Id);
                }
            }

            var imageFiles = Directory.Exists(LibraryDirectory)
                ? Directory.EnumerateFiles(
                    LibraryDirectory,
                    "*.png",
                    SearchOption.TopDirectoryOnly)
                : Enumerable.Empty<string>();

            var imageCount = 0;
            var orphanedCount = 0;
            long imageBytes = 0;
            long orphanedBytes = 0;

            foreach (var imagePath in imageFiles)
            {
                var fileInfo = new FileInfo(imagePath);
                imageCount++;
                imageBytes = checked(imageBytes + fileInfo.Length);

                if (!referencedImages.Contains(fileInfo.Name))
                {
                    orphanedCount++;
                    orphanedBytes = checked(orphanedBytes + fileInfo.Length);
                }
            }

            return new PdfSnapshotStorageInfo(
                items.Length,
                healthyImageCount,
                missingImageCount,
                damagedImageCount,
                imageCount,
                imageBytes,
                orphanedCount,
                orphanedBytes,
                missingSnapshotIds,
                damagedSnapshotIds);
        }
    }

    public static PdfSnapshotCleanupResult RemoveOrphanedImages()
    {
        lock (Sync)
        {
            var items = ReadItems();
            var referencedImages = GetReferencedImageNames(items);

            if (!Directory.Exists(LibraryDirectory))
                return new PdfSnapshotCleanupResult(0, 0);

            var deletedCount = 0;
            long freedBytes = 0;
            var imageFiles = Directory.EnumerateFiles(
                LibraryDirectory,
                "*.png",
                SearchOption.TopDirectoryOnly)
                .ToArray();

            foreach (var imagePath in imageFiles)
            {
                var fileName = Path.GetFileName(imagePath);
                if (referencedImages.Contains(fileName))
                    continue;

                var fileInfo = new FileInfo(imagePath);
                var fileLength = fileInfo.Length;
                File.Delete(imagePath);

                deletedCount++;
                freedBytes = checked(freedBytes + fileLength);
            }

            return new PdfSnapshotCleanupResult(deletedCount, freedBytes);
        }
    }

    private static HashSet<string> GetReferencedImageNames(
        IEnumerable<PdfSnapshotLibraryItem> items)
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var fileName = item.ImageFileName;
            if (string.IsNullOrWhiteSpace(fileName) ||
                !string.Equals(
                    Path.GetFileName(fileName),
                    fileName,
                    StringComparison.Ordinal))
            {
                continue;
            }

            referenced.Add(fileName);
        }

        return referenced;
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
