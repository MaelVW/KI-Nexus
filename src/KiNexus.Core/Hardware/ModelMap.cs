namespace KiNexus.Core.Hardware;

/// <summary>Ein Bereich der App und die Modelle, die dort arbeiten (Create-Hub → „Welches Modell wo“).</summary>
/// <param name="Setup">Befehl zum Einrichten, wenn nichts da ist. Leer = in Windows eingebaut.</param>
public sealed record ModelArea(string Category, string Area, string Where, IReadOnlyList<string> Models, string Setup)
{
    public bool IsReady => Models.Count > 0;

    public string ModelsText => Models.Count == 0 ? "fehlt" : string.Join(", ", Models);

    public string StatusText => IsReady ? "bereit" : $"einrichten: {Setup}";
}

/// <summary>
/// Schaut in die Modell-Ordner und sagt pro Bereich, welches Modell arbeitet. Nur Dateinamen, nichts wird geladen.
/// Gruppen: Sprache, Bild, Video und Ton, Wissen und Text.
/// </summary>
public static class ModelMap
{
    public static IReadOnlyList<ModelArea> Build(string modelsDirectory, IEnumerable<string> chatKis, string? loadedKi)
    {
        var kis = chatKis.ToList();
        return
        [
            new("Sprache", "Chat und Tools", "Chat, Gespräch, Unter-Chats der Tools", loadedKi is null ? kis : [$"{loadedKi} (geladen)", .. kis.Where(k => k != loadedKi)], "Create-Hub → Neue KI"),
            new("Bild", "Bilder erzeugen", "Studio → Bild, Tool Bild", Files(modelsDirectory, @"image\diffusion_models", ".gguf", ".safetensors"), @"setup-video.ps1 -Images"),
            new("Bild", "Hintergrund entfernen", "Studio → Bearbeiten, Tool Bildbearbeitung", Files(modelsDirectory, @"image\background_removal", ".safetensors"), @"setup-video.ps1 -ImageTools"),
            new("Bild", "Hochskalieren", "Studio → Bearbeiten", Files(modelsDirectory, @"image\upscale_models", ".pth", ".safetensors"), @"setup-video.ps1 -ImageTools"),
            new("Bild", "3D aus Bild", "Studio → Bearbeiten → 3D", Files(modelsDirectory, @"image\checkpoints", ".safetensors"), @"setup-video.ps1 -Model3D"),
            new("Video und Ton", "Video", "Studio → Video, Szenen, Tool Video", Files(modelsDirectory, @"video\diffusion_models", ".gguf", ".safetensors"), @"setup-video.ps1 -Models"),
            new("Video und Ton", "Musik", "Mixer → Musik, Tool Musik", Files(modelsDirectory, @"music\diffusion_models", ".safetensors", ".gguf"), @"setup-video.ps1 -Music"),
            new("Video und Ton", "Hören (Sprache zu Text)", "Mikrofon im Chat, Gespräch, Protokoll", Folders(modelsDirectory, "voice", "whisper-"), "setup-voice.ps1"),
            new("Video und Ton", "Sprechen", "Vorlesen, Gespräch, Tool Sprechen", [.. Folders(modelsDirectory, "voice", "piper"), .. Folders(modelsDirectory, "voice", "chatterbox")], "setup-voice.ps1"),
            new("Video und Ton", "Sprecher trennen", "Protokoll", Folders(modelsDirectory, "voice", "sprecher"), "setup-protokoll.ps1"),
            new("Wissen und Text", "Wissen (Suche)", "Tool Wissen", Files(modelsDirectory, "wissen", ".gguf"), "setup-wissen.ps1"),
            new("Wissen und Text", "Texterkennung", "Tool Texterkennung, gescannte PDFs im Wissen", ["Windows-Texterkennung (eingebaut)"], ""),
        ];
    }

    private static List<string> Files(string root, string folder, params string[] extensions)
    {
        var path = Path.Combine(root, folder);
        return Directory.Exists(path)
            ? [.. Directory.EnumerateFiles(path).Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }

    private static List<string> Folders(string root, string folder, string prefix)
    {
        var path = Path.Combine(root, folder);
        return Directory.Exists(path)
            ? [.. Directory.EnumerateDirectories(path).Select(Path.GetFileName).OfType<string>()
                .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Directory.EnumerateFileSystemEntries(Path.Combine(path, name)).Any())
                .Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }
}
