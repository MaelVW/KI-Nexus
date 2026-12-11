using System.Text.Json;
using KiNexus.Core.Chats;
using KiNexus.Core.Kis;
using KiNexus.Core.Video;

namespace KiNexus.Core.Tools;

/// <summary>Bildbearbeitung im Chat: Hintergrund entfernen oder ein Bild 2×/4× hochskalieren.</summary>
public sealed class ImageEditTool(StudioRunner studio, Func<string?> hardwareProblem) : ITool
{
    public string Name => "bildbearbeitung";

    public string DisplayName => "Bild bearbeiten";

    public string ShortDescription =>
        "Entfernt den Hintergrund eines Bilds oder skaliert es 2×/4× hoch. Das Original bleibt unverändert; maskiertes Ersetzen geht im Studio.";

    public string? Unavailable(KiProfile ki) => hardwareProblem();

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        if (hardwareProblem() is { } problem)
        {
            return ToolResult.Error(problem);
        }

        if (studio.BusyProblem() is { } busy)
        {
            return ToolResult.Error(busy);
        }

        var last = LastChatImage(invocation);
        var attached = invocation.UserImages.FirstOrDefault(File.Exists);
        if (last is null && attached is null)
        {
            return ToolResult.Error("Häng zuerst ein Bild an oder erzeuge vorher eines im Chat.");
        }

        var sources = new List<string>();
        if (last is not null)
        {
            sources.Add("letztes_bild");
        }

        if (attached is not null)
        {
            sources.Add("angehaengtes_bild");
        }

        var tools = new List<SubTool>
        {
            new("bild_bearbeiten", "Entfernt den Hintergrund oder skaliert das Bild hoch. Danach ist die Arbeit fertig.",
                ToolSchema.Object(
                    ("aktion", ToolSchema.Choice("Gewünschte Bearbeitung", "hintergrund_entfernen", "2x", "4x"), true),
                    ("quelle", ToolSchema.Choice("Ausgangsbild", [.. sources]), false)),
                (args, token) => EditAsync(args, last, attached, invocation.ChatId, host, token)),
        };

        var instructions = """
            Du bearbeitest ein vorhandenes Bild für den Benutzer. Rufe bild_bearbeiten genau einmal auf.
            Wähle die Aktion nach dem Wunsch: Hintergrund entfernen, 2× oder 4× hochskalieren.
            Hat der Benutzer zu dieser Frage ein Bild angehängt, nimm das. Sonst das letzte Bild aus diesem Chat.
            Wenn der Wunsch eine Stelle ersetzt oder verändert, erkläre kurz, dass dafür eine Maske nötig ist:
            Studio öffnen, Bearbeiten wählen, Stelle anmalen und den neuen Inhalt beschreiben.
            Das Original wird nie überschrieben. Nach dem Werkzeug ist deine Arbeit fertig.
            """;
        var result = await SubAgent.RunAsync(invocation.Ki, instructions, invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: 2, MaxAnswerTokens: 600), ct).ConfigureAwait(false);
        return result.Images.Count == 0
            ? ToolResult.Error(result.Text.Length > 0 ? $"Kein bearbeitetes Bild entstanden: {result.Text}" : "Kein bearbeitetes Bild entstanden.")
            : new ToolResult(result.Text, result.Images, EndsTurn: true, result.Data);
    }

    /// <summary>
    /// Das letzte Bild im Chat, egal von welchem Tool (Bild, Bildbearbeitung, Code …) oder vom Benutzer angehängt.
    /// Videos, deren Vorschaubilder und Tonaufnahmen zählen nicht.
    /// </summary>
    public static string? LastChatImage(ToolInvocation invocation) => invocation.ChatMedia.LastOrDefault(IsStillImage);

    private static bool IsStillImage(string path) =>
        !AttachmentStore.IsVideo(path) && !AttachmentStore.IsAudio(path) && !IsVideoFrame(path)
        && VideoRequest.ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()) && File.Exists(path);

    /// <summary>Vorschau- und Schlussbilder von Videos im Chat (neben video.mp4 liegen video.png und video.last.png).</summary>
    private static bool IsVideoFrame(string path) =>
        path.EndsWith(".last.png", StringComparison.OrdinalIgnoreCase)
        || File.Exists(Path.ChangeExtension(path, ".mp4"));

    private async Task<SubToolOutput> EditAsync(JsonElement args, string? last, string? attached, long chatId, IToolHost host, CancellationToken ct)
    {
        var source = ToolSchema.GetText(args, "quelle") switch
        {
            "letztes_bild" => last,
            "angehaengtes_bild" => attached,
            _ => attached ?? last,
        };
        if (source is null || !File.Exists(source))
        {
            return new SubToolOutput("Das gewählte Ausgangsbild gibt es nicht mehr. Bitte häng es nochmals an.", Finish: true);
        }

        var operation = ToolSchema.GetText(args, "aktion") switch
        {
            "hintergrund_entfernen" => ImageEditOperation.RemoveBackground,
            "2x" => ImageEditOperation.Upscale2x,
            "4x" => ImageEditOperation.Upscale4x,
            _ => (ImageEditOperation?)null,
        };
        if (operation is null)
        {
            return new SubToolOutput("Diese Bildbearbeitung gibt es nicht.", Finish: true);
        }

        var request = new ImageEditRequest(operation.Value, source);
        if (request.Problem() is { } requestProblem)
        {
            return new SubToolOutput(requestProblem, Finish: true);
        }

        if (studio.Backend.SetupProblem(request, models: null) is { } setupProblem)
        {
            return new SubToolOutput(setupProblem, Finish: true);
        }

        var action = operation.Value switch
        {
            ImageEditOperation.RemoveBackground => "den Hintergrund entfernen",
            ImageEditOperation.Upscale2x => "das Bild 2× hochskalieren",
            ImageEditOperation.Upscale4x => "das Bild 4× hochskalieren",
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        if (!await host.ConfirmAsync("Bild bearbeiten?", $"Die KI möchte {action}. Das Original bleibt unverändert; das Ergebnis kommt als neuer Anhang in diesen Chat.",
                "Bearbeiten", ConfirmRisk.Low).ConfigureAwait(false))
        {
            host.Report(new ToolStep("hinweis", "Bildbearbeitung abgelehnt"));
            return new SubToolOutput("Der Benutzer hat die Bildbearbeitung abgelehnt. Nichts wurde geändert.", Finish: true);
        }

        IReadOnlyList<string> stored = [];
        await studio.SessionAsync("Bildbearbeitung", host, async token =>
        {
            var done = (ImageDone)await StudioRunner.FollowAsync(
                studio.Backend.GenerateImageEditAsync(request, models: null, token), host, "", token).ConfigureAwait(false);
            stored = studio.StoreImages(chatId, done.ImagePaths);
        }, ct).ConfigureAwait(false);

        var summary = operation.Value switch
        {
            ImageEditOperation.RemoveBackground => "Der Hintergrund wurde entfernt.",
            ImageEditOperation.Upscale2x => "Das Bild wurde 2× hochskaliert.",
            ImageEditOperation.Upscale4x => "Das Bild wurde 4× hochskaliert.",
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        // Fürs nächste Mal merken („und jetzt noch den Hintergrund weg“).
        var data = stored.Count > 0 ? new Dictionary<string, string> { [ImageTool.Keys.Image] = stored[0] } : null;
        return new SubToolOutput(summary, stored, Finish: true, data);
    }
}
