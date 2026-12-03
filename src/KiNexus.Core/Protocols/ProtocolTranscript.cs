using System.Globalization;
using System.Text;

namespace KiNexus.Core.Protocols;

/// <summary>Ein Wort aus Whisper mit Zeit in Sekunden.</summary>
public sealed record TranscriptWord(double Start, double End, string Text);

/// <summary>Ein Abschnitt, in dem ein Sprecher redet (Sprecher-Nummer ab 0, aus sherpa-onnx).</summary>
public sealed record SpeakerTurn(double Start, double End, int Speaker);

/// <summary>Was die Spracherkennung liefert. Note: Hinweis, z.B. warum die Sprecher nicht getrennt sind.</summary>
public sealed record TranscriptResult(double Duration, IReadOnlyList<TranscriptWord> Words, IReadOnlyList<SpeakerTurn> Turns, string? Note);

/// <summary>Ein Absatz im Transkript: ein Sprecher am Stück.</summary>
public sealed record TranscriptSection(string Speaker, double Start, double End, string Text);

/// <summary>Macht aus einer Aufnahme Wörter und Sprecher-Abschnitte (Engines: faster-whisper und sherpa-onnx).</summary>
public interface IProtocolTranscriber
{
    /// <summary>Was fehlt, oder null, wenn alles eingerichtet ist.</summary>
    string? Problem();

    /// <param name="speakers">Anzahl Sprecher, wenn bekannt, sonst -1 (erkennt sie selbst).</param>
    Task<TranscriptResult> TranscribeAsync(string audioPath, int speakers, IProgress<string>? progress, CancellationToken ct);
}

/// <summary>Führt Wörter und Sprecher zusammen und schreibt das Transkript.</summary>
public static class ProtocolTranscript
{
    /// <summary>Neuer Absatz nach so langer Pause, auch beim gleichen Sprecher.</summary>
    public const double ParagraphPauseSeconds = 20;

    /// <summary>
    /// Jedes Wort bekommt den Sprecher, der in seiner Mitte redet (sonst den nächsten Abschnitt).
    /// Sprecher heissen nach ihrem ersten Auftritt „Sprecher 1“, „Sprecher 2“ …; ohne Abschnitte gibt es nur „Sprecher 1“.
    /// </summary>
    public static IReadOnlyList<TranscriptSection> Merge(IReadOnlyList<TranscriptWord> words, IReadOnlyList<SpeakerTurn> turns)
    {
        var names = new Dictionary<int, string>();
        var sections = new List<TranscriptSection>();
        string? speaker = null;
        var text = new StringBuilder();
        double start = 0, end = 0;

        foreach (var word in words.OrderBy(w => w.Start))
        {
            var id = SpeakerAt((word.Start + word.End) / 2, turns);
            if (!names.TryGetValue(id, out var name))
            {
                name = $"Sprecher {names.Count + 1}";
                names[id] = name;
            }

            if (speaker is not null && (name != speaker || word.Start - end > ParagraphPauseSeconds))
            {
                sections.Add(new TranscriptSection(speaker, start, end, text.ToString()));
                text.Clear();
            }

            if (text.Length == 0)
            {
                start = word.Start;
            }
            else
            {
                text.Append(' ');
            }

            text.Append(word.Text.Trim());
            speaker = name;
            end = word.End;
        }

        if (speaker is not null)
        {
            sections.Add(new TranscriptSection(speaker, start, end, text.ToString()));
        }

        return sections;
    }

    private static int SpeakerAt(double time, IReadOnlyList<SpeakerTurn> turns)
    {
        if (turns.Count == 0)
        {
            return 0;
        }

        var best = turns[0];
        var bestDistance = double.MaxValue;
        foreach (var turn in turns)
        {
            var distance = time < turn.Start ? turn.Start - time : time > turn.End ? time - turn.End : 0;
            if (distance < bestDistance)
            {
                (best, bestDistance) = (turn, distance);
            }
        }

        return best.Speaker;
    }

    /// <summary>Benennt Sprecher um (z.B. „Sprecher 1“ → „Anna“). Unbekannte Namen bleiben.</summary>
    public static IReadOnlyList<TranscriptSection> Rename(IReadOnlyList<TranscriptSection> sections, IReadOnlyDictionary<string, string> names) =>
        [.. sections.Select(s => names.TryGetValue(s.Speaker, out var name) && !string.IsNullOrWhiteSpace(name) ? s with { Speaker = name.Trim() } : s)];

    /// <summary>Transkript als Markdown: pro Absatz Zeitmarke und Sprecher.</summary>
    public static string ToMarkdown(IReadOnlyList<TranscriptSection> sections)
    {
        var text = new StringBuilder();
        foreach (var section in sections)
        {
            text.Append("**[").Append(Time(section.Start)).Append("] ").Append(section.Speaker).Append(":** ").Append(section.Text).Append("\n\n");
        }

        return text.ToString().TrimEnd() + "\n";
    }

    /// <summary>Zeit als m:ss oder h:mm:ss.</summary>
    public static string Time(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }
}
