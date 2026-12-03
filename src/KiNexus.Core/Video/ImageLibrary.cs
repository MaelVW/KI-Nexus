using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace KiNexus.Core.Video;

/// <summary>
/// Die fertigen Bilder in data/images (Bauplan Bild, B2): pro Bild eine PNG und eine JSON-Datei.
/// Die Einträge sind <see cref="VideoEntry"/> mit <see cref="VideoEntry.Kind"/> = "bild". So zeigt die Galerie Bilder und Videos gemeinsam.
/// </summary>
public sealed class ImageLibrary(string directory, ILogger<ImageLibrary> logger)
{
    public string Directory => directory;

    /// <summary>Unterordner für private Bilder (data/images/privat).</summary>
    public string PrivateDirectory => Path.Combine(directory, VideoLibrary.PrivateFolderName);

    /// <summary>Nimmt die Bilder eines Auftrags auf, eines pro Datei. Die Dateien werden aus dem Rohordner verschoben.</summary>
    public async Task<IReadOnlyList<VideoEntry>> AddAsync(ImageDone done, ImageRequest request, ImageModelSet models, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(models);
        System.IO.Directory.CreateDirectory(directory);

        var entries = new List<VideoEntry>();
        var now = DateTimeOffset.Now;
        var albumId = $"album-{now:yyyyMMdd-HHmmss-fff}";
        for (var i = 0; i < done.ImagePaths.Count; i++)
        {
            var source = done.ImagePaths[i];
            var id = UniqueId(directory, VideoLibrary.CleanName(Path.GetFileNameWithoutExtension(source)) + (done.ImagePaths.Count > 1 ? $"_{i + 1}" : ""));
            var path = Path.Combine(directory, id + ".png");
            File.Move(source, path);

            // Kopien der Referenzbilder, damit "Nochmal" auch geht, wenn die Originale weg sind.
            var references = new List<string>();
            foreach (var (reference, number) in (request.ReferenceImages ?? []).Where(File.Exists).Select((r, n) => (r, n + 1)))
            {
                var name = $"{id}_ref{number}{Path.GetExtension(reference).ToLowerInvariant()}";
                File.Copy(reference, Path.Combine(directory, name), overwrite: true);
                references.Add(name);
            }

            string? sourceCopy = null;
            if (request.SourceImage is { } sourceImage && File.Exists(sourceImage))
            {
                sourceCopy = $"{id}_vorlage{Path.GetExtension(sourceImage).ToLowerInvariant()}";
                File.Copy(sourceImage, Path.Combine(directory, sourceCopy), overwrite: true);
            }

            var entry = new VideoEntry
            {
                Id = id,
                Kind = VideoEntry.ImageKind,
                Prompt = request.Prompt.Trim(),
                Width = request.Width,
                Height = request.Height,
                Seed = request.Seed,
                BatchIndex = i,
                BatchCount = done.ImagePaths.Count,
                AlbumId = done.ImagePaths.Count > 1 ? albumId : null,
                ReferenceImages = references,
                ReferenceImagePaths = [.. references.Select(name => Path.Combine(directory, name))],
                SourceImage = sourceCopy,
                SourceImagePath = sourceCopy is null ? null : Path.Combine(directory, sourceCopy),
                Strength = request.Strength,
                Model = models.Name,
                GenerationSeconds = done.Seconds,
                // Gleiche Zeit plus eine Millisekunde pro Bild: So bleibt die Reihenfolge in der Galerie fest.
                CreatedAt = now.AddMilliseconds(-i),
                VideoPath = path,
                ThumbnailPath = path,
            };
            await using (var stream = File.Create(Path.Combine(directory, id + ".json")))
            {
                await JsonSerializer.SerializeAsync(stream, entry, JsonDefaults.Options, ct).ConfigureAwait(false);
            }

            entries.Add(entry);
        }

        logger.LogInformation("{Count} Bilder gespeichert ({Width}×{Height}, Seed {Seed}).", entries.Count, request.Width, request.Height, request.Seed);
        return entries;
    }

    /// <summary>Ein bearbeitetes Bild speichern. Das Ausgangsbild bleibt erhalten und liegt als Kopie neben dem Ergebnis.</summary>
    public async Task<VideoEntry> AddEditedAsync(ImageDone done, ImageEditRequest request, string model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (done.ImagePaths.Count != 1)
        {
            throw new ArgumentException("Eine Bildbearbeitung muss genau ein Ergebnis liefern.", nameof(done));
        }

        if (request.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(request));
        }

        var category = CategoryOf(request.Operation);
        var directory = GalleryFiles.Folder(Directory, category);
        System.IO.Directory.CreateDirectory(directory);
        var source = done.ImagePaths[0];
        var id = UniqueId(directory, VideoLibrary.CleanName(Path.GetFileNameWithoutExtension(source)));
        var path = Path.Combine(directory, id + ".png");
        if (request.Operation == ImageEditOperation.To3D)
        {
            // 3D: das Modell liegt als id.glb neben einem Vorschaubild (das Ausgangsbild), damit die Galerie es zeigen kann.
            File.Move(source, Path.Combine(directory, id + ".glb"));
            File.Copy(request.SourceImage, path);
        }
        else
        {
            File.Move(source, path);
        }

        var sourceName = id + "_vorlage" + Path.GetExtension(request.SourceImage).ToLowerInvariant();
        File.Copy(request.SourceImage, Path.Combine(directory, sourceName));
        var prompt = request.Operation switch
        {
            ImageEditOperation.RemoveBackground => "Hintergrund entfernt",
            ImageEditOperation.Upscale2x => "2× hochskaliert",
            ImageEditOperation.Upscale4x => "4× hochskaliert",
            ImageEditOperation.Inpaint => request.Prompt!.Trim(),
            ImageEditOperation.To3D => $"3D-Modell ({id}.glb)",
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
        var entry = new VideoEntry
        {
            Id = id,
            Kind = VideoEntry.ImageKind,
            Category = category,
            Prompt = prompt,
            Width = request.Width * request.UpscaleFactor,
            Height = request.Height * request.UpscaleFactor,
            SourceImage = sourceName,
            SourceImagePath = Path.Combine(directory, sourceName),
            Model = model,
            GenerationSeconds = done.Seconds,
            CreatedAt = DateTimeOffset.Now,
            VideoPath = path,
            ThumbnailPath = path,
        };
        await using (var stream = File.Create(Path.Combine(directory, id + ".json")))
        {
            await JsonSerializer.SerializeAsync(stream, entry, JsonDefaults.Options, ct).ConfigureAwait(false);
        }

        logger.LogInformation("Bearbeitetes Bild {Id} gespeichert ({Operation}, {Width}×{Height}).",
            id, request.Operation, entry.Width, entry.Height);
        return entry;
    }

    /// <summary>Alle Bilder (auch die privaten), das neueste zuerst. Einträge ohne PNG fallen weg.</summary>
    public async Task<IReadOnlyList<VideoEntry>> LoadAllAsync(CancellationToken ct)
    {
        var entries = new List<VideoEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, isPrivate) in new[] { (directory, false), (PrivateDirectory, true) })
        {
            foreach (var category in GalleryFiles.ImageCategories)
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

                    // Ältere Bearbeitungen und 3D-Modelle lagen im Hauptordner: einmal in ihren Unterordner verschieben.
                    if (category.Length == 0 && GuessCategory(entry) is { Length: > 0 } guessed)
                    {
                        entry = await MoveToCategoryAsync(entry, root, guessed, ct).ConfigureAwait(false);
                    }

                    seen.Add(Path.GetFullPath(Path.ChangeExtension(entry.VideoPath, ".json")));
                    entries.Add(entry);
                }
            }
        }

        return [.. entries.OrderByDescending(e => e.CreatedAt)];
    }

    /// <summary>Unterordner für eine Bearbeitung.</summary>
    public static string CategoryOf(ImageEditOperation operation) => operation switch
    {
        ImageEditOperation.To3D => GalleryFiles.Model3D,
        ImageEditOperation.RemoveBackground => GalleryFiles.RemovedBackground,
        ImageEditOperation.Inpaint => GalleryFiles.Inpainted,
        _ => GalleryFiles.Upscaled,
    };

    /// <summary>Für alte Einträge im Hauptordner: woran man eine Bearbeitung erkennt. "Stellen ersetzen" ist nicht sicher erkennbar und bleibt.</summary>
    internal static string GuessCategory(VideoEntry entry) =>
        entry.HasModel3D ? GalleryFiles.Model3D
        : entry.SourceImage is null ? ""
        : entry.Prompt switch
        {
            "Hintergrund entfernt" => GalleryFiles.RemovedBackground,
            "2× hochskaliert" or "4× hochskaliert" => GalleryFiles.Upscaled,
            _ => "",
        };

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
            logger.LogWarning(ex, "Bild {Id} liess sich nicht nach {Category} verschieben.", entry.Id, category);
            return entry;
        }
    }

    /// <summary>In den Privatordner oder zurück. PNG, JSON, Referenzen und Vorlage werden verschoben.</summary>
    public async Task<VideoEntry> SetPrivateAsync(VideoEntry entry, bool isPrivate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsPrivate == isPrivate)
        {
            return entry;
        }

        var target = GalleryFiles.Folder(isPrivate ? PrivateDirectory : directory, entry.Category);
        GalleryFiles.Move(FilesOf(entry), target);
        logger.LogInformation("Bild {Id} {Where}.", entry.Id, isPrivate ? "in den Privatordner verschoben" : "aus dem Privatordner geholt");
        return await LoadOneAsync(target, entry.Id, isPrivate, entry.Category, ct).ConfigureAwait(false)
            ?? throw new IOException($"Bild {entry.Id} ist nach dem Verschieben nicht lesbar.");
    }

    private async Task<VideoEntry?> LoadOneAsync(string folder, string id, bool isPrivate, string category, CancellationToken ct)
    {
        var file = Path.Combine(folder, id + ".json");
        try
        {
            await using var stream = File.OpenRead(file);
            var entry = await JsonSerializer.DeserializeAsync<VideoEntry>(stream, JsonDefaults.Options, ct).ConfigureAwait(false);
            var image = Path.Combine(folder, id + ".png");
            if (entry is null || !File.Exists(image))
            {
                return null;
            }

            return entry with
            {
                Id = id,
                Kind = VideoEntry.ImageKind,
                IsPrivate = isPrivate,
                Category = category,
                VideoPath = image,
                ThumbnailPath = image,
                ReferenceImagePaths = [.. entry.ReferenceImages.Select(name => Path.Combine(folder, name)).Where(File.Exists)],
                SourceImagePath = entry.SourceImage is { } source && File.Exists(Path.Combine(folder, source)) ? Path.Combine(folder, source) : null,
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Bild-Eintrag {File} ist nicht lesbar.", file);
            return null;
        }
    }

    /// <summary>PNG, JSON, Referenzbilder und Vorlage eines Bilds, z.B. zum Löschen oder Verschieben.</summary>
    public IReadOnlyList<string> FilesOf(VideoEntry entry)
    {
        var folder = GalleryFiles.Folder(entry.IsPrivate ? PrivateDirectory : directory, entry.Category);
        return
        [
            .. new[] { ".png", ".json", ".glb" }.Select(ext => Path.Combine(folder, entry.Id + ext)).Where(File.Exists),
            .. entry.ReferenceImagePaths.Where(File.Exists),
            .. entry.SourceImagePath is { } source && File.Exists(source) ? [source] : Array.Empty<string>(),
        ];
    }

    private static string UniqueId(string directory, string baseName)
    {
        var id = baseName;
        for (var i = 2; File.Exists(Path.Combine(directory, id + ".png")) || File.Exists(Path.Combine(directory, id + ".json")); i++)
        {
            id = $"{baseName}-{i}";
        }

        return id;
    }
}
