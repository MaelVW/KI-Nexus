using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KiNexus.Core.Chats;
using KiNexus.Core.Kis;
using KiNexus.Core.Video;

namespace KiNexus.Core.Tools;

/// <summary>Was Video- und Szenen-Tool gemeinsam haben: Modelle, Formate, Startbild, Anleitung für LTX-2.3.</summary>
public static class VideoToolShared
{
    public const double FrameRate = 25;

    public static class Keys
    {
        public const string Prompt = "prompt";
        public const string Negative = "negativ";
        public const string Model = "modell";
        public const string Format = "format";
        public const string Seconds = "sekunden";
        public const string Seed = "seed";
        public const string Video = "video";
    }

    public static readonly IReadOnlyDictionary<string, (int Width, int Height)> Formats = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase)
    {
        ["quer"] = (768, 512),
        ["hochkant"] = (512, 768),
        ["klein"] = (512, 320),
    };

    public const string PromptGuide = """
        Prompts für LTX-2.3 (Video mit Ton): ein englischer Absatz, 50 bis 120 Wörter, Gegenwart.
        Reihenfolge: Hauptfigur und Aussehen, Handlung und Bewegung über die Zeit, Ort, Kamera (Winkel, Bewegung),
        Licht und Farben, Ton (Geräusche, Musik, gesprochene Sätze in Anführungszeichen).
        Nur so viel Handlung, wie in die Sekunden passt. Konkret und bildhaft, keine Liste.
        Startet das Video mit einem Bild, beschreib dessen Motiv weiter und wie es sich bewegt.
        """;

    public static string ModelLines(IReadOnlyList<VideoModelChoice> models) => string.Join("\n", models.Select(m =>
        $"- {m.Name}: {m.Note}{(m.ToModelSet().IsDev ? " Rechnet mit Negativ-Prompt (dev, langsamer)." : " Beachtet den Negativ-Prompt nicht (distilled, schnell).")}"));

    public static VideoModelChoice Choose(IReadOnlyList<VideoModelChoice> models, string name) =>
        models.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) ?? models[0];

    public static long Seed(JsonElement args) => ToolSchema.GetNumber(args, "seed") is int given and > 0 ? given : Random.Shared.Next(1, int.MaxValue);

    /// <summary>
    /// Das Startbild: keine, das angehängte Bild, das letzte Bild im Chat oder das letzte Bild des letzten Videos (zum Weitermachen).
    /// Gibt null zurück, wenn es keines gibt.
    /// </summary>
    public static string? StartImage(string choice, ToolInvocation invocation) => choice switch
    {
        "angehaengtes_bild" => invocation.UserImages.FirstOrDefault(File.Exists),
        "letztes_bild" => invocation.ChatMedia.LastOrDefault(p => !AttachmentStore.IsVideo(p) && !AttachmentStore.IsAudio(p) && File.Exists(p)),
        "letztes_video" => invocation.ChatMedia.Where(AttachmentStore.IsVideo).Select(AttachmentStore.LastFrameFor).LastOrDefault(File.Exists),
        _ => null,
    };

    public static string StartImageHelp(ToolInvocation invocation)
    {
        var text = new StringBuilder();
        if (invocation.UserImages.Count > 0)
        {
            text.Append("- angehaengtes_bild: das Bild, das der Benutzer an die Frage gehängt hat.\n");
        }

        if (invocation.ChatMedia.Any(p => !AttachmentStore.IsVideo(p) && !AttachmentStore.IsAudio(p)))
        {
            text.Append("- letztes_bild: das letzte Bild im Chat (z.B. vom Tool Bild), für „mach daraus ein Video“.\n");
        }

        if (invocation.ChatMedia.Any(AttachmentStore.IsVideo))
        {
            text.Append("- letztes_video: das letzte Bild des letzten Videos, für „mach weiter“.\n");
        }

        return text.Length == 0 ? "Es gibt kein Startbild im Chat. Nimm startbild keine.\n" : "Startbilder:\n" + text;
    }

    public static ToolRun? LastVideo(IReadOnlyList<ToolRun> runs) =>
        runs.LastOrDefault(r => !r.Failed && r.Data.TryGetValue(Keys.Video, out var path) && File.Exists(path));

    public static IReadOnlyList<VideoModelChoice> Usable(Func<IReadOnlyList<VideoModelChoice>> find) => [.. find().Where(m => m.IsUsable)];

    public const string NoModel = "Es ist kein Videomodell eingerichtet. Im Studio (Tab Video) zuerst LTX-2.3 einrichten.";

    public static JsonNode StartImageSchema() =>
        ToolSchema.Choice("Startbild des Videos", "keine", "angehaengtes_bild", "letztes_bild", "letztes_video");

}

/// <summary>
/// Video aus dem Chat: Der Unter-Chat schreibt den Prompt für LTX-2.3 und wählt Länge, Format und Startbild.
/// Dann entlädt sich die Chat-KI, das Studio rechnet, und das Video (mit Vorschau) kommt in den Chat, nicht in die Galerie.
/// </summary>
public sealed class VideoTool(StudioRunner studio, Func<IReadOnlyList<VideoModelChoice>> findModels, Func<string?> hardwareProblem) : ITool
{
    public string Name => "video";

    public string DisplayName => "Video";

    public string ShortDescription =>
        "Erzeugt ein kurzes Video mit Ton (2 bis 10 Sekunden) nach einer Beschreibung und zeigt es im Chat. "
        + "Auch aus einem Bild im Chat oder als Fortsetzung des letzten Videos.";

    public string? Unavailable(KiProfile ki) => hardwareProblem();

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var models = VideoToolShared.Usable(findModels);
        if (models.Count == 0)
        {
            return ToolResult.Error(VideoToolShared.NoModel);
        }

        if (studio.BusyProblem() is { } busy)
        {
            return ToolResult.Error(busy);
        }

        var tools = new List<SubTool>
        {
            new("video_erzeugen", "Erzeugt das Video. Danach ist die Arbeit fertig.",
                ToolSchema.Object(
                    ("prompt", ToolSchema.Text("Englischer Video-Prompt (ein Absatz)."), true),
                    ("negativ", ToolSchema.Text("Was nicht vorkommen soll (englisch). Wirkt nur bei dev-Modellen."), false),
                    ("modell", ToolSchema.Choice("Videomodell", [.. models.Select(m => m.Name)]), false),
                    ("format", ToolSchema.Choice("Format", [.. VideoToolShared.Formats.Keys]), false),
                    ("sekunden", ToolSchema.Number("Länge, 2 bis 10 Sekunden (Standard 4)"), false),
                    ("ton", ToolSchema.Flag("Mit Ton (Standard ja)"), false),
                    ("startbild", VideoToolShared.StartImageSchema(), false),
                    ("seed", ToolSchema.Number("Startzahl. Leer = zufällig."), false)),
                (args, token) => GenerateAsync(args, models, invocation, host, token)),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(models, VideoToolShared.LastVideo(invocation.PreviousRuns), invocation),
            invocation.Task, tools, host, new SubAgentLimits(MaxSteps: 3, MaxAnswerTokens: 1500), ct).ConfigureAwait(false);
        return result.Images.Count == 0
            ? ToolResult.Error(result.Text.Length > 0 ? $"Kein Video entstanden: {result.Text}" : "Kein Video entstanden.")
            : new ToolResult(result.Text, result.Images, EndsTurn: true, result.Data);
    }

    public static string Instructions(IReadOnlyList<VideoModelChoice> models, ToolRun? last, ToolInvocation invocation)
    {
        var text = new StringBuilder("Du erzeugst ein Video für eine andere KI mit video_erzeugen (genau einmal).\n");
        text.Append(VideoToolShared.PromptGuide).Append("\nModelle:\n").Append(VideoToolShared.ModelLines(models)).Append('\n');
        text.Append("Formate: quer (768×512), hochkant (512×768), klein (512×320, schnell zum Ausprobieren).\n");
        text.Append("Länge: Standard 4 Sekunden. Längere Videos brauchen deutlich mehr Zeit (ca. 1 Minute pro Sekunde).\n");
        text.Append(VideoToolShared.StartImageHelp(invocation));
        if (last is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"""

                Letztes Video in diesem Chat:
                Prompt: {last.Data.GetValueOrDefault(VideoToolShared.Keys.Prompt)}
                Modell: {last.Data.GetValueOrDefault(VideoToolShared.Keys.Model)}, {last.Data.GetValueOrDefault(VideoToolShared.Keys.Format)}, {last.Data.GetValueOrDefault(VideoToolShared.Keys.Seconds)} s, Seed {last.Data.GetValueOrDefault(VideoToolShared.Keys.Seed)}
                Ist der Auftrag eine Änderung daran: Prompt anpassen, gleiches Modell, Format und gleicher Seed.
                Soll es weitergehen: startbild letztes_video und beschreiben, was als Nächstes passiert.

                """);
        }

        text.Append("Nach video_erzeugen bist du fertig.");
        return text.ToString();
    }

    private async Task<SubToolOutput> GenerateAsync(JsonElement args, IReadOnlyList<VideoModelChoice> models, ToolInvocation invocation,
        IToolHost host, CancellationToken ct)
    {
        var prompt = ToolSchema.GetText(args, "prompt").Trim();
        var negative = ToolSchema.GetText(args, "negativ").Trim();
        var choice = VideoToolShared.Choose(models, ToolSchema.GetText(args, "modell"));
        var formatName = VideoToolShared.Formats.ContainsKey(ToolSchema.GetText(args, "format")) ? ToolSchema.GetText(args, "format").ToLowerInvariant() : "quer";
        var (width, height) = VideoToolShared.Formats[formatName];
        var seconds = Math.Clamp(ToolSchema.GetNumber(args, "sekunden") ?? 4, 2, 10);
        var withAudio = !args.TryGetProperty("ton", out _) || ToolSchema.GetFlag(args, "ton");
        var start = VideoToolShared.StartImage(ToolSchema.GetText(args, "startbild"), invocation);
        var seed = VideoToolShared.Seed(args);
        var set = choice.ToModelSet();
        var request = new VideoRequest(prompt, width, height, VideoRequest.FramesFor(seconds, VideoToolShared.FrameRate), VideoToolShared.FrameRate,
            seed, withAudio, negative.Length > 0 ? negative : null, start, SaveLastFrame: true);
        if (request.Problem() is { } problem)
        {
            return new SubToolOutput(problem);
        }

        if (studio.Backend.SetupProblem(set) is { } setup)
        {
            return new SubToolOutput($"{choice.Name} geht nicht: {setup}", Finish: true);
        }

        string stored = "";
        await studio.SessionAsync(string.Create(CultureInfo.InvariantCulture, $"{choice.Name} rechnet ein Video ({seconds} s, dauert einige Minuten)"), host,
            async token =>
            {
                var done = (VideoDone)await StudioRunner.FollowAsync(studio.Backend.GenerateAsync(request, set, token), host, "", token).ConfigureAwait(false);
                stored = studio.StoreVideo(invocation.ChatId, done);
            }, ct).ConfigureAwait(false);

        var data = new Dictionary<string, string>
        {
            [VideoToolShared.Keys.Prompt] = prompt,
            [VideoToolShared.Keys.Negative] = negative,
            [VideoToolShared.Keys.Model] = choice.Name,
            [VideoToolShared.Keys.Format] = formatName,
            [VideoToolShared.Keys.Seconds] = seconds.ToString(CultureInfo.InvariantCulture),
            [VideoToolShared.Keys.Seed] = seed.ToString(CultureInfo.InvariantCulture),
            [VideoToolShared.Keys.Video] = stored,
        };
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"Hier ist das Video ({choice.Name}, {width}×{height}, {seconds} s{(withAudio ? " mit Ton" : "")}, Seed {seed}{(start is null ? "" : ", mit Startbild")}). "
            + $"Anklicken spielt es ab.\n\nPrompt: {prompt}");
        return new SubToolOutput(summary, [stored], Finish: true, data);
    }
}

/// <summary>
/// Szenen aus dem Chat: ein längeres Video aus mehreren Clips. Jede Szene startet mit dem letzten Bild der vorherigen,
/// am Schluss werden die Clips zusammengesetzt (wie im Studio, Modus Szenen). Das Video kommt in den Chat.
/// </summary>
/// <param name="compose">Setzt Clips zu einem Video zusammen (PyAV aus der ComfyUI-Umgebung). Gibt die Länge in Sekunden zurück.</param>
/// <param name="workDirectory">Arbeitsordner für das Zusammensetzen (wird danach aufgeräumt).</param>
public sealed class SceneTool(
    StudioRunner studio,
    Func<IReadOnlyList<VideoModelChoice>> findModels,
    Func<string?> hardwareProblem,
    Func<IReadOnlyList<string>, string, CancellationToken, Task<double>> compose,
    string workDirectory) : ITool
{
    public const int MaxScenes = 6;

    public string Name => "szenen";

    public string DisplayName => "Szenen";

    public string ShortDescription =>
        "Erzeugt ein längeres Video aus mehreren Szenen (je 2 bis 8 Sekunden, bis 6 Szenen), die nahtlos ineinander übergehen, "
        + "und zeigt es im Chat. Für kleine Geschichten und Abläufe.";

    public string? Unavailable(KiProfile ki) => hardwareProblem();

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var models = VideoToolShared.Usable(findModels);
        if (models.Count == 0)
        {
            return ToolResult.Error(VideoToolShared.NoModel);
        }

        if (studio.BusyProblem() is { } busy)
        {
            return ToolResult.Error(busy);
        }

        var tools = new List<SubTool>
        {
            new("szenen_erzeugen", "Erzeugt alle Szenen und setzt sie zusammen. Danach ist die Arbeit fertig.",
                ToolSchema.Object(
                    ("stil", ToolSchema.Text("Englischer Stil für alle Szenen (Look, Licht, Kamera, Ton), ein Satz."), false),
                    ("szenen", ToolSchema.Text("Eine Szene pro Zeile: \"Sekunden | englischer Prompt\", z.B. \"4 | A fox walks ...\""), true),
                    ("modell", ToolSchema.Choice("Videomodell", [.. models.Select(m => m.Name)]), false),
                    ("format", ToolSchema.Choice("Format", [.. VideoToolShared.Formats.Keys]), false),
                    ("ton", ToolSchema.Flag("Mit Ton (Standard ja)"), false),
                    ("startbild", VideoToolShared.StartImageSchema(), false),
                    ("seed", ToolSchema.Number("Startzahl. Leer = zufällig."), false)),
                (args, token) => GenerateAsync(args, models, invocation, host, token)),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(models, invocation), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: 3, MaxAnswerTokens: 3000), ct).ConfigureAwait(false);
        return result.Images.Count == 0
            ? ToolResult.Error(result.Text.Length > 0 ? $"Kein Video entstanden: {result.Text}" : "Kein Video entstanden.")
            : new ToolResult(result.Text, result.Images, EndsTurn: true, result.Data);
    }

    public static string Instructions(IReadOnlyList<VideoModelChoice> models, ToolInvocation invocation) =>
        "Du planst ein Video aus mehreren Szenen für eine andere KI und erzeugst es mit szenen_erzeugen (genau einmal).\n"
        + VideoToolShared.PromptGuide
        + string.Create(CultureInfo.InvariantCulture, $"""

            Szenen:
            - 2 bis {MaxScenes} Szenen, je {SceneProject.MinSeconds:0} bis {SceneProject.MaxSeconds:0} Sekunden. Jede Szene startet mit dem letzten Bild der vorherigen.
            - Darum: gleiche Figuren, gleicher Ort und gleiche Kleidung über alle Szenen, jede Szene ist der nächste Moment.
            - Jede Zeile ein eigener, vollständiger Prompt (die Szene sieht die anderen nicht). Den gemeinsamen Look ins Feld stil.
            - Jede Sekunde braucht ca. 1 Minute Rechenzeit. Halte es kurz, wenn der Benutzer nichts anderes sagt (z.B. 3 Szenen à 4 s).

            Modelle:

            """)
        + VideoToolShared.ModelLines(models) + "\n"
        + "Formate: quer (768×512), hochkant (512×768), klein (512×320).\n"
        + VideoToolShared.StartImageHelp(invocation)
        + "Nach szenen_erzeugen bist du fertig.";

    private async Task<SubToolOutput> GenerateAsync(JsonElement args, IReadOnlyList<VideoModelChoice> models, ToolInvocation invocation,
        IToolHost host, CancellationToken ct)
    {
        var scenes = SceneProject.ParseText(ToolSchema.GetText(args, "szenen"));
        if (scenes.Count == 0)
        {
            return new SubToolOutput("Keine Szenen gefunden. Eine Szene pro Zeile: \"Sekunden | Prompt\".");
        }

        if (scenes.Count > MaxScenes)
        {
            return new SubToolOutput($"Höchstens {MaxScenes} Szenen. Fasse zusammen und versuch es nochmals.");
        }

        var style = ToolSchema.GetText(args, "stil").Trim();
        var choice = VideoToolShared.Choose(models, ToolSchema.GetText(args, "modell"));
        var formatName = VideoToolShared.Formats.ContainsKey(ToolSchema.GetText(args, "format")) ? ToolSchema.GetText(args, "format").ToLowerInvariant() : "quer";
        var (width, height) = VideoToolShared.Formats[formatName];
        var withAudio = !args.TryGetProperty("ton", out _) || ToolSchema.GetFlag(args, "ton");
        var seed = VideoToolShared.Seed(args);
        var set = choice.ToModelSet();
        if (studio.Backend.SetupProblem(set) is { } setup)
        {
            return new SubToolOutput($"{choice.Name} geht nicht: {setup}", Finish: true);
        }

        var start = VideoToolShared.StartImage(ToolSchema.GetText(args, "startbild"), invocation);
        var folder = Path.Combine(workDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var raw = new List<VideoDone>();
        var total = scenes.Sum(s => Math.Clamp(s.Seconds, SceneProject.MinSeconds, SceneProject.MaxSeconds));
        var stored = "";
        try
        {
            await studio.SessionAsync(string.Create(CultureInfo.InvariantCulture, $"{choice.Name} rechnet {scenes.Count} Szenen ({total:0} s, dauert eine Weile)"), host,
                async token =>
                {
                    for (var i = 0; i < scenes.Count; i++)
                    {
                        var seconds = Math.Clamp(scenes[i].Seconds, SceneProject.MinSeconds, SceneProject.MaxSeconds);
                        var prompt = style.Length == 0 ? scenes[i].Prompt.Trim() : $"{scenes[i].Prompt.Trim()} {style}";
                        var request = new VideoRequest(prompt, width, height, VideoRequest.FramesFor(seconds, VideoToolShared.FrameRate), VideoToolShared.FrameRate,
                            seed + i, withAudio, null, start, SaveLastFrame: true);
                        if (request.Problem() is { } problem)
                        {
                            throw new InvalidOperationException($"Szene {i + 1}: {problem}");
                        }

                        host.Report(new ToolStep("hinweis", $"Szene {i + 1} von {scenes.Count} startet"));
                        var done = (VideoDone)await StudioRunner.FollowAsync(studio.Backend.GenerateAsync(request, set, token), host, $"Szene {i + 1}: ", token)
                            .ConfigureAwait(false);
                        raw.Add(done);
                        start = done.LastFramePath ?? throw new InvalidOperationException($"Szene {i + 1} hat kein letztes Bild geliefert.");
                    }

                    host.Report(new ToolStep("hinweis", $"Setze {raw.Count} Szenen zusammen"));
                    var output = Path.Combine(folder, "szenen.mp4");
                    await compose([.. raw.Select(r => r.VideoPath)], output, token).ConfigureAwait(false);
                    stored = studio.StoreVideo(invocation.ChatId, new VideoDone(output, raw.Sum(r => r.Seconds), raw[0].ThumbnailPath, raw[^1].LastFramePath));
                }, ct).ConfigureAwait(false);
        }
        finally
        {
            foreach (var done in raw)
            {
                studio.TryDelete(done.VideoPath);
                foreach (var extra in new[] { done.ThumbnailPath, done.LastFramePath })
                {
                    if (extra is not null)
                    {
                        studio.TryDelete(extra);
                    }
                }
            }

            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // Aufräumen ist nicht wichtig genug für einen Fehler.
            }
        }

        var data = new Dictionary<string, string>
        {
            [VideoToolShared.Keys.Prompt] = string.Join(" / ", scenes.Select(s => s.Prompt)),
            [VideoToolShared.Keys.Model] = choice.Name,
            [VideoToolShared.Keys.Format] = formatName,
            [VideoToolShared.Keys.Seconds] = total.ToString("0", CultureInfo.InvariantCulture),
            [VideoToolShared.Keys.Seed] = seed.ToString(CultureInfo.InvariantCulture),
            [VideoToolShared.Keys.Video] = stored,
        };
        var list = string.Join("\n", scenes.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"{i + 1}. ({Math.Clamp(s.Seconds, SceneProject.MinSeconds, SceneProject.MaxSeconds):0} s) {s.Prompt}")));
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"Hier ist das Video aus {scenes.Count} Szenen ({choice.Name}, {width}×{height}, {total:0} s{(withAudio ? " mit Ton" : "")}, Seed {seed}). Anklicken spielt es ab.\n\n")
            + (style.Length > 0 ? $"Stil: {style}\n" : "") + list;
        return new SubToolOutput(summary, [stored], Finish: true, data);
    }
}
