using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using KiNexus.Core.Inference;

namespace KiNexus.Core.Video;

/// <summary>Ein fertiges Musikstück: MP3 und daneben eine JSON-Datei mit allem, was zum Stück geführt hat.</summary>
public sealed class MusicEntry
{
    public string Title { get; set; } = "";
    public string Tags { get; set; } = "";
    public string Lyrics { get; set; } = "";
    public double Seconds { get; set; }
    public int Bpm { get; set; }
    public string KeyScale { get; set; } = "";
    public string Language { get; set; } = "";
    public long Seed { get; set; }
    public string Model { get; set; } = "";
    public double GenerationSeconds { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>Voller Pfad zur MP3-Datei (nicht gespeichert, beim Lesen gesetzt).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AudioPath { get; set; } = "";

    public bool IsInstrumental => string.IsNullOrWhiteSpace(Lyrics) || Lyrics.Trim().Equals(MusicRequest.InstrumentalLyrics, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Die Musik in data/musik (Mixer-Tab). Ein Stück = name.mp3 + name.json.</summary>
public sealed partial class MusicLibrary(string directory)
{
    private static readonly JsonSerializerOptions Json = new(JsonDefaults.Options) { WriteIndented = true };

    public string Directory => directory;

    /// <summary>Verschiebt die MP3 von ComfyUI in die Bibliothek und schreibt die Angaben daneben.</summary>
    public MusicEntry Add(MusicDone done, MusicRequest request, MusicModelSet models, string title)
    {
        System.IO.Directory.CreateDirectory(directory);
        var name = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{Slug(title)}");
        var target = Path.Combine(directory, name + Path.GetExtension(done.AudioPath));
        File.Move(done.AudioPath, target, overwrite: true);
        var entry = new MusicEntry
        {
            Title = title.Trim().Length > 0 ? title.Trim() : "Ohne Titel",
            Tags = request.Tags.Trim(),
            Lyrics = request.EffectiveLyrics,
            Seconds = request.Seconds,
            Bpm = request.Bpm,
            KeyScale = request.KeyScale,
            Language = request.Language,
            Seed = request.Seed,
            Model = models.Name,
            GenerationSeconds = Math.Round(done.Seconds, 1),
            AudioPath = target,
        };
        File.WriteAllText(Path.ChangeExtension(target, ".json"), JsonSerializer.Serialize(entry, Json));
        return entry;
    }

    /// <summary>Alle Stücke, neueste zuerst. MP3s ohne JSON erscheinen mit ihrem Dateinamen.</summary>
    public IReadOnlyList<MusicEntry> List()
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return [];
        }

        var entries = new List<MusicEntry>();
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.mp3").OrderByDescending(f => f.Name, StringComparer.Ordinal))
        {
            MusicEntry? entry = null;
            var json = Path.ChangeExtension(file.FullName, ".json");
            if (File.Exists(json))
            {
                try
                {
                    entry = JsonSerializer.Deserialize<MusicEntry>(File.ReadAllText(json), Json);
                }
                catch (JsonException)
                {
                    entry = null;
                }
            }

            entry ??= new MusicEntry { Title = Path.GetFileNameWithoutExtension(file.Name), CreatedAt = file.LastWriteTime };
            entry.AudioPath = file.FullName;
            entries.Add(entry);
        }

        return entries;
    }

    public void Delete(MusicEntry entry)
    {
        foreach (var file in new[] { entry.AudioPath, Path.ChangeExtension(entry.AudioPath, ".json") })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    public static string Slug(string title)
    {
        var text = title.ToLowerInvariant().Replace("ä", "ae", StringComparison.Ordinal).Replace("ö", "oe", StringComparison.Ordinal)
            .Replace("ü", "ue", StringComparison.Ordinal);
        var slug = NotWord().Replace(text, "-").Trim('-');
        return slug.Length == 0 ? "musik" : slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotWord();
}

/// <summary>
/// Die KI schreibt aus einer Idee Stil-Stichworte und einen Liedtext für ACE-Step (Mixer → Musik, Tool Musik).
/// Antwort-Form: TITEL:, STIL:, TEMPO:, TONART:, dann LIEDTEXT: mit [verse], [chorus], [bridge].
/// </summary>
public static partial class MusicLyricsWriter
{
    public const string SystemPrompt = """
        You write songs for the music model ACE-Step 1.5. From the user's idea write:
        TITLE: a short song title (in the song language)
        STYLE: 4 to 10 English comma-separated tags: genre, instruments, vocal type (e.g. female vocals), mood, production
        BPM: a number between 60 and 180
        KEY: e.g. C major or A minor
        LYRICS:
        then the lyrics in the requested language, with section tags on their own line: [verse], [chorus], [bridge], [outro].
        Keep lines short and singable, rhyme where natural. For an instrumental write only [Instrumental] under LYRICS.
        Answer in exactly this format, nothing else.
        """;

    public static IReadOnlyList<ChatMessage> Messages(string idea, string languageName, double seconds, bool instrumental) =>
    [
        new ChatMessage(ChatRole.System, SystemPrompt),
        new ChatMessage(ChatRole.User, string.Create(CultureInfo.InvariantCulture,
            $"Idea: {idea.Trim()}\nLanguage of the lyrics: {languageName}\nLength: about {seconds:0} seconds{(instrumental ? "\nInstrumental, no vocals." : "")}")),
    ];

    /// <summary>Liest die Antwort. Fehlt etwas, bleibt das Feld leer bzw. 0.</summary>
    public static (string Title, string Tags, int Bpm, string Key, string Lyrics) Parse(string answer)
    {
        var text = ThinkBlock().Replace(answer ?? "", "").Replace("\r", "", StringComparison.Ordinal).Trim();
        string Field(string name) => Line(name).Match(text) is { Success: true } m ? m.Groups[1].Value.Trim().Trim('"', '*') : "";
        var lyricsStart = LyricsLabel().Match(text);
        var lyrics = lyricsStart.Success ? text[(lyricsStart.Index + lyricsStart.Length)..].Trim() : "";
        var bpm = int.TryParse(Field("BPM"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? Math.Clamp(b, MusicRequest.MinBpm, MusicRequest.MaxBpm) : 0;
        var key = NormalizeKey(Field("KEY"));
        return (Field("TITLE"), Field("STYLE"), bpm, key, lyrics);
    }

    /// <summary>"a minor" → "A minor", "F# Major" → "F# major". Unbekannt → "".</summary>
    public static string NormalizeKey(string key)
    {
        var parts = key.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return "";
        }

        var root = char.ToUpperInvariant(parts[0][0]) + parts[0][1..].ToLowerInvariant();
        var normalized = $"{root} {parts[1].ToLowerInvariant()}";
        return MusicRequest.KeyScales.Contains(normalized) ? normalized : "";
    }

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();

    [GeneratedRegex(@"^\s*\**LYRICS\**\s*:\s*", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex LyricsLabel();

    private static Regex Line(string name) => new($@"^\s*\**{name}\**\s*:\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
}
