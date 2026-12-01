using System.Globalization;

namespace KiNexus.Core.Video;

/// <summary>
/// Ein Musik-Auftrag (Bauplan Musik und Stimmen, M-1): ACE-Step 1.5 über ComfyUI, wie Bild und Video.
/// </summary>
/// <param name="Tags">Stil in Stichworten, am besten Englisch: Genre, Instrumente, Stimme, Stimmung, z.B. "pop, female vocals, piano, warm".</param>
/// <param name="Lyrics">Liedtext mit Abschnitten wie [verse], [chorus], [bridge]. Leer oder <see cref="InstrumentalLyrics"/> = ohne Gesang.</param>
/// <param name="Seconds">Länge in Sekunden.</param>
/// <param name="Language">Sprache des Gesangs (ISO-Code, z.B. "de", "en").</param>
/// <param name="KeyScale">Tonart, z.B. "C major" oder "A minor".</param>
public sealed record MusicRequest(
    string Tags,
    string Lyrics = "",
    double Seconds = 60,
    int Bpm = 120,
    string KeyScale = "C major",
    string TimeSignature = "4",
    string Language = "de",
    long Seed = 42)
{
    /// <summary>So schreibt ACE-Step ein Stück ohne Gesang.</summary>
    public const string InstrumentalLyrics = "[Instrumental]";

    public const double MinSeconds = 10;

    /// <summary>Länger geht technisch, braucht auf 8 GB aber viel Zeit und Speicher.</summary>
    public const double MaxSeconds = 240;

    public const int MinBpm = 40;
    public const int MaxBpm = 220;

    public static IReadOnlyList<string> KeyScales { get; } =
        [.. new[] { "major", "minor" }.SelectMany(q => new[] { "C", "C#", "Db", "D", "D#", "Eb", "E", "F", "F#", "Gb", "G", "G#", "Ab", "A", "A#", "Bb", "B" }.Select(r => $"{r} {q}"))];

    public static IReadOnlyList<string> TimeSignatures { get; } = ["2", "3", "4", "6"];

    /// <summary>Sprachen, die ACE-Step kennt (Auswahl für die Oberfläche).</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages { get; } =
    [
        ("de", "Deutsch"), ("en", "Englisch"), ("fr", "Französisch"), ("it", "Italienisch"), ("es", "Spanisch"), ("pt", "Portugiesisch"),
        ("nl", "Niederländisch"), ("ja", "Japanisch"), ("ko", "Koreanisch"), ("zh", "Chinesisch"),
    ];

    public bool IsInstrumental => string.IsNullOrWhiteSpace(Lyrics) || Lyrics.Trim().Equals(InstrumentalLyrics, StringComparison.OrdinalIgnoreCase);

    /// <summary>Was ACE-Step als Text bekommt (ohne Text: [Instrumental]).</summary>
    public string EffectiveLyrics => IsInstrumental ? InstrumentalLyrics : Lyrics.Trim();

    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Tags))
        {
            return "Der Stil ist leer. Beschreib Genre, Instrumente und Stimmung (z.B. „pop, piano, warm“).";
        }

        if (Seconds is < MinSeconds or > MaxSeconds)
        {
            return Text($"Die Länge muss zwischen {MinSeconds:0} und {MaxSeconds:0} Sekunden liegen (jetzt {Seconds:0}).");
        }

        if (Bpm is < MinBpm or > MaxBpm)
        {
            return Text($"Das Tempo muss zwischen {MinBpm} und {MaxBpm} BPM liegen (jetzt {Bpm}).");
        }

        if (!KeyScales.Contains(KeyScale))
        {
            return $"Unbekannte Tonart „{KeyScale}“. Beispiele: C major, A minor.";
        }

        return TimeSignatures.Contains(TimeSignature) ? null : $"Unbekannter Takt „{TimeSignature}“ (erlaubt: 2, 3, 4, 6).";
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Dateien für ACE-Step 1.5 (in models/music/diffusion_models, text_encoders, vae) und die Einstellungen fürs Entrauschen.
/// Turbo braucht 8 Schritte und rechnet mit CFG 1. Das Sprachmodell (1.7B) plant Melodie und Gesang vor.
/// </summary>
public sealed record MusicModelSet(string Name, string Model, string TextEncoder, string PlannerModel, string Vae, int Steps = 8, double Shift = 3)
{
    public static MusicModelSet AceStep15Turbo { get; } = new(
        "ACE-Step 1.5 Turbo",
        "acestep_v1.5_turbo.safetensors",
        "qwen_0.6b_ace15.safetensors",
        "qwen_1.7b_ace15.safetensors",
        "ace_1.5_vae.safetensors");

    /// <summary>Herkunft: Comfy-Org/ace_step_1.5_ComfyUI_files (Apache 2.0), Unterordner split_files.</summary>
    public const string Repository = "Comfy-Org/ace_step_1.5_ComfyUI_files";

    /// <summary>Ein LoRA aus models/music/loras (Stil-Zusatz, z.B. von Hugging Face). Null = ohne.</summary>
    public string? Lora { get; init; }

    /// <summary>Wie stark das LoRA wirkt: 0.5 leicht, 1.0 voll.</summary>
    public double LoraStrength { get; init; } = 1.0;

    public IReadOnlyList<string> Files(string musicModelsDirectory) =>
    [
        Path.Combine(musicModelsDirectory, "diffusion_models", Model),
        Path.Combine(musicModelsDirectory, "text_encoders", TextEncoder),
        Path.Combine(musicModelsDirectory, "text_encoders", PlannerModel),
        Path.Combine(musicModelsDirectory, "vae", Vae),
        .. Lora is null ? Array.Empty<string>() : [Path.Combine(musicModelsDirectory, "loras", Lora)],
    ];

    /// <summary>Musikmodelle in models/music/diffusion_models (das eingebaute zuerst), z.B. von Hugging Face geladene.</summary>
    public static IReadOnlyList<string> FindModels(string musicModelsDirectory) => FindFiles(Path.Combine(musicModelsDirectory, "diffusion_models"), AceStep15Turbo.Model);

    /// <summary>LoRAs in models/music/loras.</summary>
    public static IReadOnlyList<string> FindLoras(string musicModelsDirectory) => FindFiles(Path.Combine(musicModelsDirectory, "loras"), null);

    private static IReadOnlyList<string> FindFiles(string folder, string? first) => !Directory.Exists(folder)
        ? []
        : [.. Directory.EnumerateFiles(folder, "*.safetensors").Select(Path.GetFileName).OfType<string>()
            .OrderByDescending(f => f == first).ThenBy(f => f, StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<string> MissingFiles(string musicModelsDirectory) => [.. Files(musicModelsDirectory).Where(f => !File.Exists(f))];
}

/// <summary>Ein Musikstück ist fertig.</summary>
public sealed record MusicDone(string AudioPath, double Seconds) : VideoProgress;
