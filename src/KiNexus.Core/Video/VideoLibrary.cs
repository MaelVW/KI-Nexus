using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace KiNexus.Core.Video;

/// <summary>
/// Ein fertiges Video oder Bild mit allem, was man zum Nachbauen braucht. Liegt als JSON neben der MP4 oder PNG.
/// Bilder (Bauplan Bild) nutzen denselben Eintrag, damit die Galerie beides gemeinsam zeigt: <see cref="Kind"/> = "bild".
/// </summary>
public sealed record VideoEntry
{
    public const string VideoKind = "video";
    public const string ImageKind = "bild";

    /// <summary>Dateiname ohne Endung, z.B. "2026-11-02_144301_seed11".</summary>
    public required string Id { get; init; }

    /// <summary>"video" oder "bild". Ältere Einträge haben nichts, das heisst Video.</summary>
    public string Kind { get; init; } = VideoKind;

    [JsonIgnore] public bool IsImage => Kind == ImageKind;

    /// <summary>Liegt im Privatordner (data/videos/privat bzw. data/images/privat): nur in der Galerie unter „Privat“ sichtbar.</summary>
    [JsonIgnore] public bool IsPrivate { get; init; }

    /// <summary>Unterordner in der Galerie, z.B. "3d", "bearbeitung/hochskaliert" oder "szenen". "" = Hauptordner. Kommt vom Speicherort.</summary>
    [JsonIgnore] public string Category { get; init; } = "";

    /// <summary>Bild: das wievielte aus demselben Auftrag (ab 0) und wie viele es waren. Gleicher Seed braucht dieselbe Anzahl.</summary>
    public int BatchIndex { get; init; }

    public int BatchCount { get; init; } = 1;

    /// <summary>Album: alle Bilder aus demselben Auftrag (Varianten) haben dieselbe AlbumId. Null bei einzelnen Bildern.</summary>
    public string? AlbumId { get; init; }

    /// <summary>
    /// Wozu das Bild in der Galerie gehört. Ältere Einträge ohne AlbumId: Prompt, Seed und Sekunde der Erzeugung
    /// (jede Variante ist eine Millisekunde früher gespeichert, das wird zurückgerechnet). Null = einzeln.
    /// </summary>
    [JsonIgnore]
    public string? AlbumKey => !IsImage || BatchCount <= 1 ? null : AlbumId ?? $"{Prompt}|{Seed}|{BatchCount}|{CreatedAt.AddMilliseconds(BatchIndex):yyyyMMddHHmmssfff}";

    /// <summary>Nur für die Galerie: wie viele Varianten das Album gerade hat (die Kachel zeigt die Zahl).</summary>
    [JsonIgnore]
    public int AlbumSize { get; set; } = 1;

    /// <summary>Bild: Dateinamen der Kopien der Referenzbilder in data/images, z.B. "…_ref1.png". Leer = ohne Referenz.</summary>
    public IReadOnlyList<string> ReferenceImages { get; init; } = [];

    [JsonIgnore] public IReadOnlyList<string> ReferenceImagePaths { get; init; } = [];

    /// <summary>Bild zu Bild: Dateiname der Kopie der Vorlage in data/images, z.B. "…_vorlage.png", und die Stärke. Null = ohne Vorlage.</summary>
    public string? SourceImage { get; init; }

    public double Strength { get; init; } = ImageRequest.DefaultStrength;

    [JsonIgnore] public string? SourceImagePath { get; init; }

    public required string Prompt { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Frames { get; init; }
    public double FrameRate { get; init; }
    public long Seed { get; init; }
    public bool WithAudio { get; init; }

    /// <summary>Bild zu Video: Dateiname der Kopie des Startbilds in data/videos, z.B. "…_start.png". Null = Text zu Video.</summary>
    public string? StartImage { get; init; }

    [JsonIgnore] public string? StartImagePath { get; init; }

    /// <summary>Name des Videomodells, z.B. "LTX-2.3 distilled (Q4_K_M)".</summary>
    public string Model { get; init; } = "";

    /// <summary>So lange hat das Erzeugen gedauert (Sekunden).</summary>
    public double GenerationSeconds { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Die MP4, bei einem Bild die PNG.</summary>
    [JsonIgnore] public string VideoPath { get; init; } = "";

    [JsonIgnore] public string? ThumbnailPath { get; init; }

    /// <summary>3D aus Bild: das Modell (.glb) neben dem Vorschaubild, sonst null.</summary>
    [JsonIgnore] public string? Model3DPath => IsImage && VideoPath.Length > 0 && File.Exists(Path.ChangeExtension(VideoPath, ".glb")) ? Path.ChangeExtension(VideoPath, ".glb") : null;

    [JsonIgnore] public bool HasModel3D => Model3DPath is not null;

    /// <summary>Länge des Videos in Sekunden.</summary>
    [JsonIgnore] public double Seconds => FrameRate > 0 ? Frames / FrameRate : 0;

    /// <summary>Derselbe Auftrag nochmals, z.B. für "Nochmal mit gleichem Seed".</summary>
    public VideoRequest ToRequest() => new(Prompt, Width, Height, Frames, FrameRate, Seed, WithAudio, StartImagePath: StartImagePath);
}

/// <summary>
/// Die fertigen Videos in data/videos: pro Video eine MP4, ein Vorschaubild (PNG) und eine JSON-Datei.
/// ComfyUI speichert zuerst in data/videos/roh. Die Bibliothek holt die Dateien von dort und gibt ihnen einen festen Namen.
/// </summary>
public sealed partial class VideoLibrary(string directory, ILogger<VideoLibrary> logger)
{
    /// <summary>Unterordner für private Einträge. Versteckt nur in der Galerie, die Dateien sind nicht verschlüsselt.</summary>
    public const string PrivateFolderName = "privat";

    public string Directory => directory;

    public string PrivateDirectory => Path.Combine(directory, PrivateFolderName);

    /// <summary>Nimmt ein fertiges Video auf. Die Dateien werden aus dem Rohordner verschoben.</summary>
    /// <param name="category">Unterordner, z.B. <see cref="GalleryFiles.Scenes"/> für Filme aus Szenen. "" = Hauptordner.</param>
    public async Task<VideoEntry> AddAsync(VideoDone done, VideoRequest request, VideoModelSet models, CancellationToken ct, string category = "")
    {
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(request);
        var directory = GalleryFiles.Folder(Directory, category);
        System.IO.Directory.CreateDirectory(directory);

        var id = UniqueId(directory, CleanName(Path.GetFileNameWithoutExtension(done.VideoPath)));
        var videoPath = Path.Combine(directory, id + ".mp4");
        File.Move(done.VideoPath, videoPath);
        string? thumbnailPath = null;
        if (done.ThumbnailPath is { } thumbnail && File.Exists(thumbnail))
        {
            thumbnailPath = Path.Combine(directory, id + ".png");
            File.Move(thumbnail, thumbnailPath);
        }

        // Bild zu Video: eine Kopie des Startbilds, damit "Nochmal" auch geht, wenn das Original weg ist.
        string? startImage = null;
        if (request.StartImagePath is { } source && File.Exists(source))
        {
            startImage = id + "_start" + Path.GetExtension(source).ToLowerInvariant();
            File.Copy(source, Path.Combine(directory, startImage), overwrite: true);
        }

        var entry = new VideoEntry
        {
            Id = id,
            Category = category,
            Prompt = request.Prompt.Trim(),
            Width = request.Width,
            Height = request.Height,
            Frames = request.Frames,
            FrameRate = request.FrameRate,
            Seed = request.Seed,
            WithAudio = request.WithAudio,
            StartImage = startImage,
            StartImagePath = startImage is null ? null : Path.Combine(directory, startImage),
            Model = models.Name,
            GenerationSeconds = done.Seconds,
            CreatedAt = DateTimeOffset.Now,
            VideoPath = videoPath,
            ThumbnailPath = thumbnailPath,
        };
        await using (var stream = File.Create(Path.Combine(directory, id + ".json")))
        {
            await JsonSerializer.SerializeAsync(stream, entry, JsonDefaults.Options, ct).ConfigureAwait(false);
        }

        logger.LogInformation("Video {Id} gespeichert ({Width}×{Height}, {Frames} Bilder).", id, entry.Width, entry.Height, entry.Frames);
        return entry;
    }

    /// <summary>Alle Videos (auch die privaten), das neueste zuerst. Einträge ohne MP4 fallen weg.</summary>
    public async Task<IReadOnlyList<VideoEntry>> LoadAllAsync(CancellationToken ct)
    {
        var entries = new List<VideoEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, isPrivate) in new[] { (directory, false), (PrivateDirectory, true) })
        {
            foreach (var category in GalleryFiles.VideoCategories)
            {
                var folder = GalleryFiles.Folder(root, category);
                if (!System.IO.Directory.Exists(folder))
                {
                    continue;
                }

                foreach (var file in System.IO.Directory.EnumerateFiles(folder, "*.json").ToList())
                {
                    if (!seen.Add(Path.GetFullPath(file)))
                    {
                        continue;
                    }

                    if (await LoadOneAsync(folder, Path.GetFileNameWithoutExtension(file), isPrivate, category, ct).ConfigureAwait(false) is not { } entry)
                    {
                        continue;
                    }

                    // Ältere Filme aus Szenen lagen im Hauptordner: einmal in den Unterordner "szenen" verschieben.
                    if (category.Length == 0 && entry.Prompt.StartsWith("Szenen „", StringComparison.Ordinal))
                    {
                        entry = await MoveToCategoryAsync(entry, root, GalleryFiles.Scenes, ct).ConfigureAwait(false);
                    }

                    seen.Add(Path.GetFullPath(Path.ChangeExtension(entry.VideoPath, ".json")));
                    entries.Add(entry);
                }
            }
        }

        return [.. entries.OrderByDescending(e => e.CreatedAt)];
    }

    private async Task<VideoEntry> MoveToCategoryAsync(VideoEntry entry, string root, string category, CancellationToken ct)
    {
        var target = GalleryFiles.Folder(root, category);
        try
        {
            GalleryFiles.Move(FilesOf(entry), target);
            return await LoadOneAsync(target, entry.Id, entry.IsPrivate, category, ct).ConfigureAwait(false) ?? entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Video {Id} liess sich nicht nach {Category} verschieben.", entry.Id, category);
            return entry;
        }
    }

    /// <summary>In den Privatordner oder zurück. Alle Dateien des Eintrags werden verschoben.</summary>
    public async Task<VideoEntry> SetPrivateAsync(VideoEntry entry, bool isPrivate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsPrivate == isPrivate)
        {
            return entry;
        }

        var target = GalleryFiles.Folder(isPrivate ? PrivateDirectory : directory, entry.Category);
        GalleryFiles.Move(FilesOf(entry), target);
        logger.LogInformation("Video {Id} {Where}.", entry.Id, isPrivate ? "in den Privatordner verschoben" : "aus dem Privatordner geholt");
        return await LoadOneAsync(target, entry.Id, isPrivate, entry.Category, ct).ConfigureAwait(false)
            ?? throw new IOException($"Video {entry.Id} ist nach dem Verschieben nicht lesbar.");
    }

    private async Task<VideoEntry?> LoadOneAsync(string folder, string id, bool isPrivate, string category, CancellationToken ct)
    {
        var file = Path.Combine(folder, id + ".json");
        try
        {
            await using var stream = File.OpenRead(file);
            var entry = await JsonSerializer.DeserializeAsync<VideoEntry>(stream, JsonDefaults.Options, ct).ConfigureAwait(false);
            var video = Path.Combine(folder, id + ".mp4");
            if (entry is null || !File.Exists(video))
            {
                return null;
            }

            var thumbnail = Path.Combine(folder, id + ".png");
            var start = entry.StartImage is { } name ? Path.Combine(folder, name) : null;
            return entry with
            {
                Id = id,
                IsPrivate = isPrivate,
                Category = category,
                VideoPath = video,
                ThumbnailPath = File.Exists(thumbnail) ? thumbnail : null,
                StartImagePath = start is not null && File.Exists(start) ? start : null,
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Video-Eintrag {File} ist nicht lesbar.", file);
            return null;
        }
    }

    /// <summary>Alle Dateien eines Videos (MP4, Vorschaubild, JSON, Startbild), z.B. zum Löschen oder Verschieben.</summary>
    public IReadOnlyList<string> FilesOf(VideoEntry entry)
    {
        var folder = GalleryFiles.Folder(entry.IsPrivate ? PrivateDirectory : directory, entry.Category);
        return
        [
            .. new[] { ".mp4", ".png", ".json" }.Select(ext => Path.Combine(folder, entry.Id + ext)).Where(File.Exists),
            .. entry.StartImagePath is { } start && File.Exists(start) ? [start] : Array.Empty<string>(),
        ];
    }

    /// <summary>ComfyUI hängt "_00001_" an. Das braucht der Name nicht.</summary>
    internal static string CleanName(string name)
    {
        var clean = CounterSuffix().Replace(name, "");
        return clean.Length > 0 ? clean : "video";
    }

    private static string UniqueId(string directory, string baseName)
    {
        var id = baseName;
        for (var i = 2; File.Exists(Path.Combine(directory, id + ".mp4")) || File.Exists(Path.Combine(directory, id + ".json")); i++)
        {
            id = $"{baseName}-{i}";
        }

        return id;
    }

    [GeneratedRegex(@"_\d{5}_$")]
    private static partial Regex CounterSuffix();
}
