using System.Text.Json.Serialization;

namespace KiNexus.Engines.HuggingFace;

/// <summary>Ein Treffer der Suche: ein Repository (Modell-Sammlung) auf Hugging Face.</summary>
/// <param name="Gated">Gesperrt: Man muss auf der Webseite zuerst die Bedingungen akzeptieren und braucht einen Token.</param>
/// <param name="Tags">Schlagwörter, z.B. "text-generation" oder "text-to-video".</param>
/// <param name="GgufArchitecture">Architektur aus dem Kopf der GGUF-Datei, wie Hugging Face sie liest (z.B. "qwen3" oder "ltxv").</param>
public sealed record HfModel(string Id, long Downloads, long Likes, DateTimeOffset? LastModified, bool Gated, string? License, string? PipelineTag,
    IReadOnlyList<string>? Tags = null, string? GgufArchitecture = null)
{
    public string Author => Id.Contains('/') ? Id[..Id.IndexOf('/')] : "";

    public string Name => Id.Contains('/') ? Id[(Id.IndexOf('/') + 1)..] : Id;
}

/// <summary>Eine Datei im Repository.</summary>
/// <param name="Path">Pfad im Repository, z.B. "Q4_K_M/modell-00001-of-00002.gguf".</param>
/// <param name="Sha256">Prüfsumme (nur bei grossen Dateien, die Hugging Face als LFS speichert).</param>
public sealed record HfFile(string Path, long Size, string? Sha256)
{
    [JsonIgnore]
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>Eine Quantisierung (Stufe der Verkleinerung) zum Herunterladen. Grosse Modelle bestehen aus mehreren Teilen.</summary>
public sealed record HfQuantOption(string Label, IReadOnlyList<HfFile> Files, bool IsRecommended)
{
    public long TotalBytes => Files.Sum(f => f.Size);

    public bool IsSplit => Files.Count > 1;
}

/// <summary>Alle GGUF-Dateien eines Repositorys, schon sortiert und gruppiert.</summary>
/// <param name="Projectors">Bild-Projektoren (mmproj). Die beste Wahl steht zuerst.</param>
/// <param name="ConversionFiles">Gibt es kein GGUF, aber safetensors: diese Dateien laden und umwandeln (K3). Sonst leer.</param>
public sealed record HfRepoFiles(string Repo, IReadOnlyList<HfQuantOption> Options, IReadOnlyList<HfFile> Projectors,
    IReadOnlyList<HfFile>? ConversionFiles = null)
{
    public bool CanConvert => ConversionFiles is { Count: > 0 };

    /// <summary>Grösse der Gewichte (safetensors) zum Umwandeln.</summary>
    public long SafetensorsBytes => ConversionFiles?.Where(f => f.Path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)).Sum(f => f.Size) ?? 0;
}

/// <summary>Was die Suche zeigt (Bauplan K3).</summary>
public enum HfSearchFilter
{
    /// <summary>Alle GGUF-Modelle (sofort nutzbar).</summary>
    Gguf,

    /// <summary>Chat-Modelle in jedem Format (safetensors werden umgewandelt).</summary>
    ChatAnyFormat,

    /// <summary>Modelle, die Bilder verstehen.</summary>
    Vision,

    /// <summary>Bildmodelle fürs Studio (GGUF).</summary>
    Image,

    /// <summary>Videomodelle fürs Studio (GGUF).</summary>
    Video,

    /// <summary>Stimmen für Piper (Mixer → Stimmen).</summary>
    Voice,

    /// <summary>Musikmodelle und LoRAs für ACE-Step (Mixer → Musik).</summary>
    Music,
}

/// <summary>Das Wichtigste aus config.json eines Repositorys.</summary>
/// <param name="Architectures">z.B. ["Qwen3ForCausalLM"]. Danach richtet sich das Umwandeln.</param>
/// <param name="BytesPerWeight">2 bei bf16/fp16, 4 bei float32 (für die Grössen-Schätzung).</param>
/// <param name="HasVision">Es gibt einen vision_config-Teil: Das Modell versteht Bilder.</param>
public sealed record HfModelConfig(IReadOnlyList<string> Architectures, int BytesPerWeight, bool HasVision);

/// <summary>Fehler beim Gespräch mit Hugging Face, mit einer Meldung für die Oberfläche.</summary>
public sealed class HuggingFaceException(string message, Exception? inner = null) : Exception(message, inner);
