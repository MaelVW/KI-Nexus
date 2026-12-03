using System.Globalization;
using System.Text;
using System.Text.Json;

namespace KiNexus.Core.Protocols;

/// <summary>Ein gespeichertes Protokoll (Ordner in data\protokolle).</summary>
public sealed record ProtocolEntry(string Folder, string Title, DateTime Created, double Duration, IReadOnlyList<string> Speakers,
    IReadOnlyList<TranscriptSection> Sections, string Summary, string? Note)
{
    public string Name => Path.GetFileName(Folder);

    public string ProtocolPath => Path.Combine(Folder, ProtocolStore.ProtocolFile);

    public string TranscriptPath => Path.Combine(Folder, ProtocolStore.TranscriptFile);
}

/// <summary>
/// Ablage: data\protokolle\&lt;datum&gt;-&lt;titel&gt;\ mit aufnahme.*, transkript.md, protokoll.md und protokoll.json.
/// protokoll.json ist die Quelle; die .md-Dateien schreibt die Ablage daraus neu (z.B. nach dem Umbenennen von Sprechern).
/// </summary>
public sealed class ProtocolStore(string root)
{
    public const string ProtocolFile = "protokoll.md";
    public const string TranscriptFile = "transkript.md";
    public const string DataFile = "protokoll.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Root => root;

    public ProtocolEntry Save(string audioPath, string? title, double duration, IReadOnlyList<TranscriptSection> sections, string summary, string? note,
        DateTime? created = null)
    {
        var when = created ?? DateTime.Now;
        var name = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(audioPath) : title.Trim();
        var folder = UniqueFolder($"{when.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture)}-{Slug(name)}");
        Directory.CreateDirectory(folder);
        if (File.Exists(audioPath))
        {
            File.Copy(audioPath, Path.Combine(folder, "aufnahme" + Path.GetExtension(audioPath).ToLowerInvariant()));
        }

        var entry = new ProtocolEntry(folder, name, when, duration, [.. sections.Select(s => s.Speaker).Distinct()], sections, summary.Trim(), note);
        Write(entry);
        return entry;
    }

    /// <summary>Gespeicherte Protokolle, neueste zuerst.</summary>
    public IReadOnlyList<ProtocolEntry> List() => !Directory.Exists(root)
        ? []
        : [.. Directory.EnumerateDirectories(root).Select(Load).OfType<ProtocolEntry>().OrderByDescending(e => e.Created)];

    /// <summary>Ein Protokoll nach Ordnername (ganz oder Anfang) oder Titel; null, wenn es keins gibt.</summary>
    public ProtocolEntry? Find(string nameOrTitle)
    {
        var all = List();
        var key = nameOrTitle.Trim();
        return all.FirstOrDefault(e => e.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(e => e.Title.Equals(key, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(e => e.Name.StartsWith(key, StringComparison.OrdinalIgnoreCase)
                                          || e.Title.Contains(key, StringComparison.OrdinalIgnoreCase));
    }

    public static ProtocolEntry? Load(string folder)
    {
        var file = Path.Combine(folder, DataFile);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            var data = JsonSerializer.Deserialize<StoredProtocol>(File.ReadAllText(file));
            return data is null ? null : new ProtocolEntry(folder, data.Title, data.Created, data.Duration, data.Speakers, data.Sections, data.Summary, data.Note);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Sprecher umbenennen (z.B. „Sprecher 1“ → „Anna“), auch in der Zusammenfassung.</summary>
    public ProtocolEntry RenameSpeakers(ProtocolEntry entry, IReadOnlyDictionary<string, string> names)
    {
        var summary = entry.Summary;
        foreach (var (old, name) in names.Where(n => !string.IsNullOrWhiteSpace(n.Value)).OrderByDescending(n => n.Key.Length))
        {
            summary = summary.Replace(old, name.Trim(), StringComparison.Ordinal);
        }

        var sections = ProtocolTranscript.Rename(entry.Sections, names);
        var renamed = entry with { Sections = sections, Speakers = [.. sections.Select(s => s.Speaker).Distinct()], Summary = summary };
        Write(renamed);
        return renamed;
    }

    public static string ToMarkdown(ProtocolEntry entry)
    {
        var text = new StringBuilder();
        text.Append("# ").Append(entry.Title).Append("\n\n");
        text.Append(CultureInfo.InvariantCulture, $"{entry.Created:dd.MM.yyyy HH:mm} · {ProtocolTranscript.Time(entry.Duration)} · {string.Join(", ", entry.Speakers)}\n\n");
        if (!string.IsNullOrWhiteSpace(entry.Note))
        {
            text.Append("> ").Append(entry.Note).Append("\n\n");
        }

        text.Append(entry.Summary.Trim()).Append("\n\nTranskript: ").Append(TranscriptFile).Append('\n');
        return text.ToString();
    }

    private void Write(ProtocolEntry entry)
    {
        var data = new StoredProtocol(entry.Title, entry.Created, entry.Duration, [.. entry.Speakers], [.. entry.Sections], entry.Summary, entry.Note);
        File.WriteAllText(Path.Combine(entry.Folder, DataFile), JsonSerializer.Serialize(data, Json));
        File.WriteAllText(entry.ProtocolPath, ToMarkdown(entry));
        File.WriteAllText(entry.TranscriptPath, $"# Transkript: {entry.Title}\n\n" + ProtocolTranscript.ToMarkdown(entry.Sections));
    }

    private string UniqueFolder(string name)
    {
        var folder = Path.Combine(root, name);
        for (var i = 2; Directory.Exists(folder); i++)
        {
            folder = Path.Combine(root, $"{name}-{i}");
        }

        return folder;
    }

    /// <summary>Titel als Ordnername: Buchstaben, Ziffern und Bindestriche, höchstens 40 Zeichen.</summary>
    public static string Slug(string title)
    {
        var text = new StringBuilder();
        foreach (var c in title.Trim().ToLowerInvariant())
        {
            text.Append(char.IsLetterOrDigit(c) ? c : '-');
        }

        var slug = string.Join('-', text.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        slug = slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
        return slug.Length > 0 ? slug : "protokoll";
    }

    private sealed record StoredProtocol(string Title, DateTime Created, double Duration, List<string> Speakers, List<TranscriptSection> Sections,
        string Summary, string? Note);
}
