using System.Globalization;
using System.Text.Json;
using KiNexus.Core.Chats;
using KiNexus.Core.Kis;
using KiNexus.Core.Video;

namespace KiNexus.Core.Tools;

/// <summary>
/// Musik aus dem Chat (Bauplan Musik und Stimmen, M-3): Der Unter-Chat schreibt Stil und Liedtext, wählt Länge, Tempo und Tonart.
/// Dann entlädt sich die Chat-KI, ACE-Step rechnet im Studio, und das Stück kommt als Audio in den Chat.
/// </summary>
public sealed class MusicTool(StudioRunner studio, AttachmentStore attachments, Func<string?> hardwareProblem) : ITool
{
    public static class Keys
    {
        public const string Title = "titel";
        public const string Tags = "stil";
        public const string Lyrics = "text";
        public const string Seconds = "sekunden";
        public const string Bpm = "bpm";
        public const string Key = "tonart";
        public const string Seed = "seed";
        public const string Audio = "datei";
    }

    public MusicModelSet Models { get; } = MusicModelSet.AceStep15Turbo;

    public string Name => "musik";

    public string DisplayName => "Musik";

    public string ShortDescription => "Komponiert ein Lied (mit Gesang oder instrumental, 30 Sekunden bis 4 Minuten) nach einer Beschreibung und legt es in den Chat. "
        + "Auch für Änderungswünsche am letzten Lied (z.B. „schneller“, „ohne Gesang“).";

    public string? Unavailable(KiProfile ki) => hardwareProblem();

    public static string Instructions(ToolRun? last) => """
        Du komponierst für eine andere KI ein Lied mit dem Musikmodell ACE-Step 1.5 und erzeugst es mit musik_erzeugen (genau einmal).
        - stil: 4 bis 10 englische Stichworte mit Komma: Genre, Instrumente, Stimme (z.B. female vocals, male vocals), Stimmung, Produktion.
        - text: Liedtext in der gewünschten Sprache (Standard Deutsch) mit Abschnitten [verse], [chorus], [bridge], [outro] je auf eigener Zeile.
          Kurze, singbare Zeilen. Instrumental: text leer lassen.
        - sekunden: Standard 60, ein ganzes Lied 120 bis 180. Viel Text braucht mehr Zeit.
        - bpm (60 bis 180), tonart (z.B. "G major", "A minor"), sprache (ISO, z.B. de, en).
        """ + (last is null ? "" : string.Create(CultureInfo.InvariantCulture, $"""

        Letztes Lied in diesem Chat:
        Titel: {last.Data.GetValueOrDefault(Keys.Title)}, Stil: {last.Data.GetValueOrDefault(Keys.Tags)}
        {last.Data.GetValueOrDefault(Keys.Seconds)} s, {last.Data.GetValueOrDefault(Keys.Bpm)} BPM, {last.Data.GetValueOrDefault(Keys.Key)}, Seed {last.Data.GetValueOrDefault(Keys.Seed)}
        Text:
        {last.Data.GetValueOrDefault(Keys.Lyrics)}
        Ist der Auftrag eine Änderung daran: das Gewünschte anpassen, sonst alles gleich lassen (auch den Seed).

        """)) + "Nach musik_erzeugen bist du fertig.";

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        if (studio.Backend.SetupProblem(Models) is { } setup)
        {
            return ToolResult.Error(setup);
        }

        if (studio.BusyProblem() is { } busy)
        {
            return ToolResult.Error(busy);
        }

        var tools = new List<SubTool>
        {
            new("musik_erzeugen", "Erzeugt das Lied. Danach ist die Arbeit fertig.",
                ToolSchema.Object(
                    ("titel", ToolSchema.Text("Kurzer Titel"), false),
                    ("stil", ToolSchema.Text("Englische Stil-Stichworte mit Komma"), true),
                    ("text", ToolSchema.Text("Liedtext mit [verse], [chorus] …; leer = instrumental"), false),
                    ("sekunden", ToolSchema.Number("Länge 30 bis 240 (Standard 60)"), false),
                    ("bpm", ToolSchema.Number("Tempo 60 bis 180"), false),
                    ("tonart", ToolSchema.Text("Tonart, z.B. C major oder A minor"), false),
                    ("sprache", ToolSchema.Text("Sprache des Gesangs (ISO, z.B. de)"), false),
                    ("seed", ToolSchema.Number("Startzahl. Leer = zufällig."), false)),
                (args, token) => GenerateAsync(args, invocation, host, token)),
        };

        var last = invocation.PreviousRuns.LastOrDefault(r => !r.Failed && r.Data.ContainsKey(Keys.Audio));
        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(last), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: 3, MaxAnswerTokens: 2500), ct).ConfigureAwait(false);
        return result.Images.Count == 0
            ? ToolResult.Error(result.Text.Length > 0 ? $"Keine Musik entstanden: {result.Text}" : "Keine Musik entstanden.")
            : new ToolResult(result.Text, result.Images, EndsTurn: true, result.Data);
    }

    /// <summary>Macht aus den Angaben der KI einen gültigen Auftrag (Grenzen, Tonart, Sprache).</summary>
    public static MusicRequest RequestFrom(JsonElement args, long fallbackSeed)
    {
        var key = MusicLyricsWriter.NormalizeKey(ToolSchema.GetText(args, "tonart"));
        var language = ToolSchema.GetText(args, "sprache").Trim().ToLowerInvariant();
        return new MusicRequest(
            ToolSchema.GetText(args, "stil").Trim(),
            ToolSchema.GetText(args, "text").Trim(),
            Math.Clamp(ToolSchema.GetNumber(args, "sekunden") ?? 60, (int)MusicRequest.MinSeconds, (int)MusicRequest.MaxSeconds),
            Math.Clamp(ToolSchema.GetNumber(args, "bpm") ?? 110, MusicRequest.MinBpm, MusicRequest.MaxBpm),
            key.Length > 0 ? key : "C major",
            "4",
            language.Length is 2 or 3 ? language : "de",
            ToolSchema.GetNumber(args, "seed") is int given and >= 0 ? given : fallbackSeed);
    }

    private async Task<SubToolOutput> GenerateAsync(JsonElement args, ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var request = RequestFrom(args, Random.Shared.Next(1, int.MaxValue));
        if (request.Problem() is { } problem)
        {
            return new SubToolOutput(problem);
        }

        var title = ToolSchema.GetText(args, "titel").Trim();
        var stored = "";
        await studio.SessionAsync(string.Create(CultureInfo.InvariantCulture, $"ACE-Step komponiert ({request.Seconds:0} s)"), host, async token =>
        {
            var done = (MusicDone)await StudioRunner.FollowAsync(studio.Backend.GenerateMusicAsync(request, Models, token), host, "", token).ConfigureAwait(false);
            stored = attachments.StoreAudio(invocation.ChatId, done.AudioPath);
            studio.TryDelete(done.AudioPath);
        }, ct).ConfigureAwait(false);

        var data = new Dictionary<string, string>
        {
            [Keys.Title] = title,
            [Keys.Tags] = request.Tags,
            [Keys.Lyrics] = request.EffectiveLyrics,
            [Keys.Seconds] = request.Seconds.ToString("0", CultureInfo.InvariantCulture),
            [Keys.Bpm] = request.Bpm.ToString(CultureInfo.InvariantCulture),
            [Keys.Key] = request.KeyScale,
            [Keys.Seed] = request.Seed.ToString(CultureInfo.InvariantCulture),
            [Keys.Audio] = stored,
        };
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"Hier ist {(title.Length > 0 ? $"„{title}“" : "das Lied")} ({request.Seconds:0} s, {request.Bpm} BPM, {request.KeyScale}, Seed {request.Seed}). "
            + $"Anklicken spielt es ab.\n\nStil: {request.Tags}")
            + (request.IsInstrumental ? "\nInstrumental." : "\n\n" + request.EffectiveLyrics);
        return new SubToolOutput(summary, [stored], Finish: true, data);
    }
}
