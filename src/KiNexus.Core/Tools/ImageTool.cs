using System.Globalization;
using System.Text;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Video;
using Microsoft.Extensions.Logging;

namespace KiNexus.Core.Tools;

/// <summary>
/// T3 Bild: Der Unter-Chat schreibt einen englischen Prompt (mit Negativ-Prompt), wählt Modell, Format und Seed.
/// Dann entlädt sich die Chat-KI, das Studio (ComfyUI) rechnet im Hintergrund, und das Bild kommt in den Chat,
/// nicht in die Galerie (Wunsch von Mael). Feedback wie „heller“ ändert das letzte Bild (gleicher Seed oder als Vorlage).
/// </summary>
public sealed class ImageTool(
    IVideoBackend backend,
    EngineManager engines,
    AttachmentStore attachments,
    Func<IReadOnlyList<ImageModelChoice>> findModels,
    Func<string?> hardwareProblem,
    ILogger<ImageTool> logger) : ITool
{
    public static class Keys
    {
        public const string Prompt = "prompt";
        public const string Negative = "negativ";
        public const string Model = "modell";
        public const string Width = "breite";
        public const string Height = "hoehe";
        public const string Seed = "seed";
        public const string Image = "bild";
    }

    private static readonly Dictionary<string, (int Width, int Height)> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        ["quadratisch"] = (1024, 1024),
        ["quer"] = (1216, 832),
        ["hochkant"] = (832, 1216),
    };

    public string Name => "bild";

    public string DisplayName => "Bild";

    public string ShortDescription =>
        "Erzeugt ein Bild nach einer Beschreibung und zeigt es im Chat. Auch für Änderungswünsche am letzten Bild (z.B. „heller“, „ohne Hut“) "
        + "oder um ein angehängtes Bild abzuwandeln.";

    public string? Unavailable(KiProfile ki) => hardwareProblem();

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var models = findModels().Where(m => m.IsUsable).ToList();
        if (models.Count == 0)
        {
            return ToolResult.Error("Es ist kein Bildmodell eingerichtet. Im Studio (Tab Bild) zuerst FLUX.2 klein einrichten.");
        }

        if (backend.State == VideoBackendState.Busy)
        {
            return ToolResult.Error("Das Studio rechnet gerade (Bild oder Video). Versuch es, wenn der Auftrag fertig ist.");
        }

        var last = LastImage(invocation.PreviousRuns);
        var userImage = invocation.UserImages.FirstOrDefault(File.Exists);
        var tools = new List<SubTool>
        {
            new("bild_erzeugen", "Erzeugt das Bild. Danach ist die Arbeit fertig.",
                ToolSchema.Object(
                    ("prompt", ToolSchema.Text("Englischer Bild-Prompt: Motiv, Umgebung, Stil, Licht, Kamera, Farben."), true),
                    ("negativ", ToolSchema.Text("Was nicht im Bild sein soll (englisch, Stichworte)."), false),
                    ("modell", ToolSchema.Choice("Bildmodell", [.. models.Select(m => m.Name)]), false),
                    ("format", ToolSchema.Choice("Bildformat", [.. Formats.Keys]), false),
                    ("anzahl", ToolSchema.Number("Anzahl Bilder, 1 bis 4"), false),
                    ("seed", ToolSchema.Number("Startzahl. Gleiche Zahl und gleicher Prompt = gleiches Bild. Leer = zufällig."), false),
                    ("vorlage", ToolSchema.Choice("Ausgangsbild", "keine", "letztes_bild", "angehaengtes_bild"), false),
                    ("nutzung", ToolSchema.Choice("abwandeln = Bild zu Bild; referenz = Motiv übernehmen (nur FLUX.2)", "abwandeln", "referenz"), false),
                    ("aenderung", ToolSchema.Number("Nur mit Vorlage beim Abwandeln: 20 = kaum ändern, 100 = ganz neu (Standard 60)"), false)),
                (args, token) => GenerateAsync(args, models, last, userImage, invocation.ChatId, host, token)),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(models, last, userImage is not null), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: 3, MaxAnswerTokens: 1200), ct).ConfigureAwait(false);
        if (result.Images.Count == 0)
        {
            return ToolResult.Error(result.Text.Length > 0 ? $"Kein Bild entstanden: {result.Text}" : "Kein Bild entstanden.");
        }

        return new ToolResult(result.Text, result.Images, EndsTurn: true, result.Data);
    }

    /// <summary>Die Anleitung für den Unter-Chat: Modelle, Formate, das letzte Bild (für Feedback).</summary>
    public static string Instructions(IReadOnlyList<ImageModelChoice> models, ToolRun? last, bool hasUserImage)
    {
        var text = new StringBuilder("""
            Du schreibst Bild-Prompts für eine andere KI und erzeugst das Bild mit bild_erzeugen (genau einmal).
            Prompt auf Englisch, konkret und bildhaft: Motiv, Umgebung, Stil (Foto, Illustration, Anime …), Licht, Perspektive, Farben.
            1 bis 4 Sätze, keine Aufzählung von Qualitätswörtern.
            Die Modelle sind destilliert und beachten den Negativ-Prompt kaum. Schreib Ausschlüsse ins Feld negativ
            und formuliere das Gewünschte im Prompt positiv (z.B. "plain white background" statt "no clutter").
            Text im Bild in Anführungszeichen in den Prompt schreiben.

            Modelle:

            """);
        foreach (var model in models)
        {
            text.Append("- ").Append(model.Name).Append(": ").Append(model.Note).Append('\n');
        }

        text.Append("Formate: quadratisch (1024×1024), quer (1216×832), hochkant (832×1216).\n");
        if (last is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"""

                Letztes Bild in diesem Chat:
                Prompt: {last.Data.GetValueOrDefault(Keys.Prompt)}
                Negativ: {last.Data.GetValueOrDefault(Keys.Negative)}
                Modell: {last.Data.GetValueOrDefault(Keys.Model)}, {last.Data.GetValueOrDefault(Keys.Width)}×{last.Data.GetValueOrDefault(Keys.Height)}, Seed {last.Data.GetValueOrDefault(Keys.Seed)}
                Ist der Auftrag eine Änderung daran (z.B. "heller", "mehr Farbe", "ohne Hut"):
                - Kleine Änderung: gleichen Prompt anpassen, gleiches Modell, gleicher Seed und gleiches Format.
                - Soll das Bild fast gleich bleiben: vorlage letztes_bild, nutzung abwandeln, aenderung 30 bis 60.

                """);
        }

        if (hasUserImage)
        {
            text.Append("""

                Der Benutzer hat ein Bild angehängt. Zum Abwandeln: vorlage angehaengtes_bild, nutzung abwandeln.
                Soll nur das Motiv (Person, Tier, Ort) übernommen werden: nutzung referenz (nur FLUX.2).

                """);
        }

        text.Append("Nach bild_erzeugen bist du fertig.");
        return text.ToString();
    }

    private async Task<SubToolOutput> GenerateAsync(System.Text.Json.JsonElement args, IReadOnlyList<ImageModelChoice> models, ToolRun? last,
        string? userImage, long chatId, IToolHost host, CancellationToken ct)
    {
        var prompt = ToolSchema.GetText(args, "prompt").Trim();
        var negative = ToolSchema.GetText(args, "negativ").Trim();
        var choice = models.FirstOrDefault(m => string.Equals(m.Name, ToolSchema.GetText(args, "modell"), StringComparison.OrdinalIgnoreCase)) ?? models[0];
        var (width, height) = Formats.GetValueOrDefault(ToolSchema.GetText(args, "format"), (1024, 1024));
        var count = Math.Clamp(ToolSchema.GetNumber(args, "anzahl") ?? 1, 1, ImageRequest.MaxCount);
        long seed = ToolSchema.GetNumber(args, "seed") is int given and >= 0 ? given : Random.Shared.Next(1, int.MaxValue);
        var template = ToolSchema.GetText(args, "vorlage") switch
        {
            "letztes_bild" => last?.Data.GetValueOrDefault(Keys.Image) is { } path && File.Exists(path) ? path : null,
            "angehaengtes_bild" => userImage,
            _ => null,
        };
        var asReference = ToolSchema.GetText(args, "nutzung") == "referenz" && choice.Set!.SupportsReferences;
        var strength = Math.Clamp((ToolSchema.GetNumber(args, "aenderung") ?? 60) / 100.0, ImageRequest.MinStrength, ImageRequest.MaxStrength);
        var request = new ImageRequest(prompt, width, height, count, seed,
            ReferenceImages: template is not null && asReference ? [template] : null,
            SourceImage: template is not null && !asReference ? template : null,
            Strength: strength);
        if (request.Problem() is { } problem)
        {
            return new SubToolOutput(problem);
        }

        if (backend.SetupProblem(choice.Set!) is { } setup)
        {
            return new SubToolOutput($"{choice.Name} geht nicht: {setup}", Finish: true);
        }

        var stored = await RenderAsync(request, choice.Set!, chatId, host, ct).ConfigureAwait(false);
        var data = new Dictionary<string, string>
        {
            [Keys.Prompt] = prompt,
            [Keys.Negative] = negative,
            [Keys.Model] = choice.Name,
            [Keys.Width] = width.ToString(CultureInfo.InvariantCulture),
            [Keys.Height] = height.ToString(CultureInfo.InvariantCulture),
            [Keys.Seed] = seed.ToString(CultureInfo.InvariantCulture),
            [Keys.Image] = stored[0],
        };
        var how = template is null ? "" : asReference ? " · mit Referenzbild" : string.Create(CultureInfo.InvariantCulture, $" · abgewandelt ({strength * 100:0} %)");
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"{(stored.Count == 1 ? "Hier ist das Bild" : $"Hier sind {stored.Count} Bilder")} ({choice.Name}, {width}×{height}, Seed {seed}{how}).\n\n"
            + $"Prompt: {prompt}{(negative.Length > 0 ? $"\nNegativ: {negative}" : "")}");
        return new SubToolOutput(summary, stored, Finish: true, data);
    }

    /// <summary>Entlädt die Chat-KI, lässt das Studio rechnen und legt die Bilder zu den Anhängen des Chats.</summary>
    private async Task<IReadOnlyList<string>> RenderAsync(ImageRequest request, ImageModelSet set, long chatId, IToolHost host, CancellationToken ct)
    {
        host.Report(new ToolStep("hinweis", $"Chat-Modell wird entladen, {set.Name} rechnet"));
        await engines.UnloadAsync(ct).ConfigureAwait(false);
        IReadOnlyList<string> raw = [];
        using (engines.Block("Gerade entsteht ein Bild für den Chat. Chatten geht wieder, wenn es fertig ist."))
        {
            try
            {
                await foreach (var progress in backend.GenerateImageAsync(request, set, ct).ConfigureAwait(false))
                {
                    switch (progress)
                    {
                        case VideoStage stage:
                            host.Report(new ToolStep("hinweis", stage.Text));
                            break;
                        case VideoStep step when step.Step == step.TotalSteps:
                            host.Report(new ToolStep("hinweis", string.Create(CultureInfo.InvariantCulture, $"{step.TotalSteps} Schritte in {step.ElapsedSeconds:0} s")));
                            break;
                        case ImageDone done:
                            raw = done.ImagePaths;
                            break;
                        case VideoFailed failed:
                            throw new InvalidOperationException(failed.Message);
                        case VideoCancelled:
                            throw new OperationCanceledException(ct);
                    }
                }
            }
            finally
            {
                await FreeMemoryAsync().ConfigureAwait(false);
            }
        }

        if (raw.Count == 0)
        {
            throw new InvalidOperationException("Das Studio hat kein Bild geliefert.");
        }

        // In den Chat, nicht in die Galerie: kopieren und die Rohdatei löschen.
        var stored = new List<string>();
        foreach (var file in raw)
        {
            stored.Add(attachments.Store(chatId, file));
            try
            {
                File.Delete(file);
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "Rohbild {File} konnte nicht gelöscht werden.", file);
            }
        }

        return stored;
    }

    private async Task FreeMemoryAsync()
    {
        try
        {
            await backend.FreeMemoryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Speicher freigeben nach dem Chat-Bild hat nicht geklappt.");
        }
    }

    /// <summary>Der letzte Lauf mit einem Bild, das es noch gibt.</summary>
    public static ToolRun? LastImage(IReadOnlyList<ToolRun> runs) =>
        runs.LastOrDefault(r => !r.Failed && r.Data.TryGetValue(Keys.Image, out var path) && File.Exists(path));
}
