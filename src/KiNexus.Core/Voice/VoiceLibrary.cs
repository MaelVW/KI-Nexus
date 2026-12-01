using System.Globalization;
using System.Text.Json;

namespace KiNexus.Core.Voice;

/// <summary>Eine eigene (geklonte) Stimme: Ordner data/stimmen/&lt;id&gt;/ mit stimme.json und referenz.(wav|mp3|flac|ogg).</summary>
public sealed class ClonedVoice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Sprache fürs Sprechen (Chatterbox), Standard Deutsch.</summary>
    public string Language { get; set; } = "de";

    /// <summary>Gefühl: 0.25 ruhig, 0.5 normal, 1.0 sehr lebhaft.</summary>
    public double Exaggeration { get; set; } = 0.5;

    /// <summary>Wie genau sich die Stimme an die Vorlage hält (CFG). Kleiner = langsamer und ruhiger.</summary>
    public double Cfg { get; set; } = 0.5;

    /// <summary>Bestätigt: Das ist die eigene Stimme oder die Person hat zugestimmt. Ohne das legt die App keine Stimme an.</summary>
    public bool Consent { get; set; }

    public string ReferenceFile { get; set; } = "referenz.wav";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>
/// Welche Stimme gemeint ist, als ein Text (gespeichert z.B. in <c>KiVoiceOptions.Voice</c>):
/// ein Piper-Name wie "de_DE-ramona-low", "chatterbox" für die eingebaute Chatterbox-Stimme oder "stimme:&lt;id&gt;" für eine eigene.
/// </summary>
public static class VoiceRefs
{
    public const string ClonePrefix = "stimme:";
    public const string ChatterboxDefault = "chatterbox";

    public static bool IsClone(string? voice) => voice?.StartsWith(ClonePrefix, StringComparison.Ordinal) == true;

    /// <summary>Braucht Chatterbox (eingebaute Chatterbox-Stimme oder eigene Stimme).</summary>
    public static bool IsChatterbox(string? voice) => IsClone(voice) || voice == ChatterboxDefault;

    public static string CloneId(string voice) => IsClone(voice) ? voice[ClonePrefix.Length..] : "";

    public static string ForClone(string id) => ClonePrefix + id;
}

/// <summary>Die eigenen Stimmen in data/stimmen (Bauplan Musik und Stimmen, S-1). Ausgaben des Stimmen-Tabs in data/stimmen/_ausgaben.</summary>
public sealed class VoiceLibrary(string directory)
{
    public const string FileName = "stimme.json";
    public const string OutputFolder = "_ausgaben";

    /// <summary>Formate, die Chatterbox (librosa) als Vorlage liest.</summary>
    public static readonly IReadOnlyList<string> AudioExtensions = [".wav", ".mp3", ".flac", ".ogg", ".m4a"];

    /// <summary>Kürzer klingt die Stimme ungenau, länger bringt kaum mehr (Chatterbox nutzt ca. 10 s).</summary>
    public const double MinSeconds = 5;

    private static readonly JsonSerializerOptions Json = new(JsonDefaults.Options) { WriteIndented = true };

    public string Directory => directory;

    public string OutputDirectory => Path.Combine(directory, OutputFolder);

    public IReadOnlyList<ClonedVoice> List()
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return [];
        }

        var voices = new List<ClonedVoice>();
        foreach (var folder in System.IO.Directory.EnumerateDirectories(directory).Where(f => !Path.GetFileName(f).StartsWith('_')))
        {
            if (Load(Path.GetFileName(folder)) is { } voice)
            {
                voices.Add(voice);
            }
        }

        return [.. voices.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public ClonedVoice? Load(string id)
    {
        var file = Path.Combine(directory, id, FileName);
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<ClonedVoice>(File.ReadAllText(file), Json) : null;
        }
        catch (JsonException)
        {
            return null; // Von Hand kaputt gemacht: nicht anbieten.
        }
    }

    public string ReferencePath(ClonedVoice voice) => Path.Combine(directory, voice.Id, voice.ReferenceFile);

    /// <summary>Legt eine Stimme an. Die Vorlage wird kopiert. Wirft mit einer verständlichen Meldung, wenn etwas fehlt.</summary>
    public ClonedVoice Create(string name, string sourceAudio, bool consent, string language = "de")
    {
        if (!consent)
        {
            throw new InvalidOperationException("Eine Stimme darf nur angelegt werden, wenn es deine eigene ist oder die Person zugestimmt hat.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("Gib der Stimme einen Namen.");
        }

        var extension = Path.GetExtension(sourceAudio).ToLowerInvariant();
        if (!AudioExtensions.Contains(extension))
        {
            throw new InvalidOperationException($"Die Vorlage muss eine Audiodatei sein ({string.Join(", ", AudioExtensions)}).");
        }

        if (!File.Exists(sourceAudio))
        {
            throw new FileNotFoundException($"Die Vorlage gibt es nicht: {sourceAudio}");
        }

        var id = UniqueId(name.Trim());
        var folder = Path.Combine(directory, id);
        System.IO.Directory.CreateDirectory(folder);
        var voice = new ClonedVoice { Id = id, Name = name.Trim(), Language = language, Consent = true, ReferenceFile = "referenz" + extension };
        File.Copy(sourceAudio, Path.Combine(folder, voice.ReferenceFile), overwrite: true);
        Save(voice);
        return voice;
    }

    public void Save(ClonedVoice voice)
    {
        var folder = Path.Combine(directory, voice.Id);
        System.IO.Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(voice, Json));
    }

    public void Delete(string id)
    {
        var folder = Path.Combine(directory, id);
        if (!string.IsNullOrEmpty(id) && System.IO.Directory.Exists(folder))
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Neue Ausgabedatei, z.B. data/stimmen/_ausgaben/2026-12-01_183012_ramona.wav.</summary>
    public string NewOutputFile(string voiceName)
    {
        System.IO.Directory.CreateDirectory(OutputDirectory);
        return Path.Combine(OutputDirectory, string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{Slug(voiceName)}.wav"));
    }

    /// <summary>Ordnername aus dem Namen: Kleinbuchstaben, Ziffern und Bindestriche.</summary>
    public static string Slug(string name)
    {
        var text = name.ToLowerInvariant().Replace("ä", "ae", StringComparison.Ordinal).Replace("ö", "oe", StringComparison.Ordinal)
            .Replace("ü", "ue", StringComparison.Ordinal);
        var slug = new string([.. text.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);
        while (slug.Contains("--", StringComparison.Ordinal))
        {
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        }

        slug = slug.Trim('-');
        return slug.Length == 0 ? "stimme" : slug;
    }

    private string UniqueId(string name)
    {
        var slug = Slug(name);
        var id = slug;
        for (var i = 2; System.IO.Directory.Exists(Path.Combine(directory, id)); i++)
        {
            id = string.Create(CultureInfo.InvariantCulture, $"{slug}-{i}");
        }

        return id;
    }
}
