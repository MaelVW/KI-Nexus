namespace KiNexus.Core.Chats;

/// <summary>
/// Bilder, die an Nachrichten hängen. Die App kopiert sie nach data/attachments/&lt;chat-id&gt;/.
/// So funktioniert der Chat auch noch, wenn das Original verschoben oder gelöscht wird.
/// </summary>
public sealed class AttachmentStore(string attachmentsDirectory)
{
    /// <summary>Formate, die llama.cpp (stb_image) und Ollama lesen können.</summary>
    public static IReadOnlyList<string> AllowedExtensions { get; } = [".png", ".jpg", ".jpeg", ".gif", ".bmp"];

    public const long MaxFileBytes = 20 * 1024 * 1024;

    public static bool IsSupportedImage(string path) =>
        AllowedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Kopiert ein Bild in den Ordner des Chats. Liegt es schon dort, bleibt es, wie es ist.</summary>
    public string Store(long chatId, string sourcePath)
    {
        var fullSource = Path.GetFullPath(sourcePath);
        var chatFolder = FolderFor(chatId);
        if (fullSource.StartsWith(chatFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return fullSource;
        }

        if (!IsSupportedImage(fullSource))
        {
            throw new InvalidDataException($"{Path.GetFileName(fullSource)}: Dieses Format geht nicht. Erlaubt sind {string.Join(", ", AllowedExtensions)}.");
        }

        var info = new FileInfo(fullSource);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"Das Bild gibt es nicht mehr: {fullSource}");
        }

        if (info.Length > MaxFileBytes)
        {
            throw new InvalidDataException($"{info.Name} ist zu gross ({info.Length / 1024 / 1024} MB). Erlaubt sind höchstens {MaxFileBytes / 1024 / 1024} MB.");
        }

        Directory.CreateDirectory(chatFolder);
        var target = Path.Combine(chatFolder, $"{Guid.NewGuid():N}{info.Extension.ToLowerInvariant()}");
        File.Copy(fullSource, target);
        return target;
    }

    /// <summary>Audio aus Tools (Sprechen, später Musik). Geht nie ans Modell, nur in die Anzeige.</summary>
    public static bool IsAudio(string path) => Path.GetExtension(path).ToLowerInvariant() is ".wav" or ".mp3" or ".flac" or ".ogg";

    /// <summary>Kopiert eine Audiodatei in den Ordner des Chats. Gibt den neuen Pfad zurück.</summary>
    public string StoreAudio(long chatId, string audioPath)
    {
        if (!File.Exists(audioPath))
        {
            throw new FileNotFoundException($"Die Audiodatei gibt es nicht: {audioPath}");
        }

        var chatFolder = FolderFor(chatId);
        Directory.CreateDirectory(chatFolder);
        var target = Path.Combine(chatFolder, $"{Guid.NewGuid():N}{Path.GetExtension(audioPath).ToLowerInvariant()}");
        File.Copy(audioPath, target);
        return target;
    }

    /// <summary>Videos aus Tools (Video, Szenen). Gehen nie ans Modell, nur in die Anzeige.</summary>
    public static bool IsVideo(string path) => Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);

    /// <summary>Die Vorschau eines Videos im Chat: gleicher Name, Endung .png.</summary>
    public static string ThumbnailFor(string videoPath) => Path.ChangeExtension(videoPath, ".png");

    /// <summary>Das letzte Bild eines Videos im Chat (Startbild für „mach weiter“).</summary>
    public static string LastFrameFor(string videoPath) => Path.ChangeExtension(videoPath, ".last.png");

    /// <summary>Kopiert ein Video aus dem Studio in den Ordner des Chats, Vorschau und letztes Bild daneben. Gibt den Pfad zum Video zurück.</summary>
    public string StoreVideo(long chatId, string videoPath, string? thumbnailPath, string? lastFramePath)
    {
        if (!File.Exists(videoPath))
        {
            throw new FileNotFoundException($"Das Video gibt es nicht: {videoPath}");
        }

        var chatFolder = FolderFor(chatId);
        Directory.CreateDirectory(chatFolder);
        var target = Path.Combine(chatFolder, $"{Guid.NewGuid():N}.mp4");
        File.Copy(videoPath, target);
        if (thumbnailPath is not null && File.Exists(thumbnailPath))
        {
            File.Copy(thumbnailPath, ThumbnailFor(target));
        }

        if (lastFramePath is not null && File.Exists(lastFramePath))
        {
            File.Copy(lastFramePath, LastFrameFor(target));
        }

        return target;
    }

    /// <summary>Löscht alle Bilder eines Chats (beim Löschen des Chats).</summary>
    public void DeleteChat(long chatId)
    {
        var folder = FolderFor(chatId);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private string FolderFor(long chatId) =>
        Path.GetFullPath(Path.Combine(attachmentsDirectory, chatId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
}
