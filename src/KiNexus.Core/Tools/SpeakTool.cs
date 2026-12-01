using KiNexus.Core.Chats;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>Eine Stimme zur Auswahl im Tool Sprechen.</summary>
/// <param name="Ref">Wie in <see cref="Voice.VoiceRefs"/>: Piper-Name, "chatterbox" oder "stimme:&lt;id&gt;".</param>
public sealed record SpeechVoice(string Ref, string Name);

/// <summary>Spricht Text in eine Datei (Piper oder Chatterbox). Umgesetzt in KiNexus.Engines (SpeechFiles).</summary>
public interface ISpeechFiles
{
    IReadOnlyList<SpeechVoice> Voices();

    /// <summary>Was fehlt für diese Stimme? Null = geht.</summary>
    string? Problem(string voice);

    /// <summary>Braucht diese Stimme die Grafikkarte (dann entlädt das Tool vorher die Chat-KI)?</summary>
    bool NeedsGpu(string voice);

    Task<string> SpeakAsync(string voice, string text, string output, CancellationToken ct);
}

/// <summary>
/// Sprechen (Bauplan Musik und Stimmen, S-3): Die KI liest einen Text mit einer Stimme vor (auch einer eigenen, geklonten).
/// Die Audiodatei kommt in den Chat (anklicken spielt sie ab).
/// </summary>
public sealed class SpeakTool(ISpeechFiles speech, AttachmentStore attachments, Inference.EngineManager engines, Func<string?> defaultVoice) : ITool
{
    public const int MaxChars = 4000;

    public string Name => "sprechen";

    public string DisplayName => "Sprechen";

    public string ShortDescription => "Liest einen Text laut vor und legt die Aufnahme in den Chat (mit der Stimme der KI oder einer gewählten, auch eigenen Stimmen). "
        + "Für Vorlesen, Sprachnachrichten oder kurze Hörstücke.";

    public string? Unavailable(KiProfile ki) => null;

    public string Instructions(KiProfile ki)
    {
        var voices = speech.Voices();
        var own = ki.Voice.Voice is { Length: > 0 } v ? v : defaultVoice();
        return "Du lässt einen Text für eine andere KI vorlesen, mit sprechen(text, stimme) (genau einmal).\n"
            + $"- Text: genau der Text, der gesprochen werden soll (höchstens {MaxChars} Zeichen), ohne Markdown, ohne Emojis, Zahlen so, wie man sie spricht.\n"
            + "- Steht im Auftrag nur ein Thema, schreib den Text selbst (kurz und gut vorlesbar).\n"
            + $"- Stimme: leer = Stimme der KI ({voices.FirstOrDefault(x => x.Ref == own)?.Name ?? "Standard"}). Sonst eine aus der Liste (Ref angeben).\n"
            + "Stimmen:\n" + string.Join("\n", voices.Select(x => $"- {x.Ref}: {x.Name}")) + "\n"
            + "Nach sprechen bist du fertig.";
    }

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var tools = new List<SubTool>
        {
            new("sprechen", "Spricht den Text in eine Audiodatei. Danach ist die Arbeit fertig.",
                ToolSchema.Object(("text", "Der Text zum Vorlesen", true), ("stimme", "Ref der Stimme, leer = Stimme der KI", false)),
                async (args, token) =>
                {
                    var text = ToolSchema.GetText(args, "text").Trim();
                    if (text.Length == 0)
                    {
                        return new SubToolOutput("Der Text ist leer.");
                    }

                    if (text.Length > MaxChars)
                    {
                        return new SubToolOutput($"Der Text ist zu lang (höchstens {MaxChars} Zeichen). Kürzen.");
                    }

                    var voice = ChooseVoice(ToolSchema.GetText(args, "stimme"), invocation.Ki);
                    if (speech.Problem(voice) is { } problem)
                    {
                        return new SubToolOutput(problem, Finish: true);
                    }

                    var name = speech.Voices().FirstOrDefault(x => x.Ref == voice)?.Name ?? voice;
                    if (speech.NeedsGpu(voice))
                    {
                        host.Report(new ToolStep("hinweis", $"Chat-Modell wird entladen, {name} spricht"));
                        await engines.UnloadAsync(token).ConfigureAwait(false);
                    }
                    else
                    {
                        host.Report(new ToolStep("hinweis", $"{name} spricht"));
                    }

                    var raw = Path.Combine(Path.GetTempPath(), $"kinexus-sprechen-{Guid.NewGuid():N}.wav");
                    try
                    {
                        await speech.SpeakAsync(voice, text, raw, token).ConfigureAwait(false);
                        var stored = attachments.StoreAudio(invocation.ChatId, raw);
                        var preview = text.Length > 300 ? text[..300] + " …" : text;
                        return new SubToolOutput($"Hier ist die Aufnahme ({name}). Anklicken spielt sie ab.\n\n„{preview}“", [stored], Finish: true,
                            new Dictionary<string, string> { ["stimme"] = voice, ["datei"] = stored });
                    }
                    finally
                    {
                        if (File.Exists(raw))
                        {
                            File.Delete(raw);
                        }
                    }
                }),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(invocation.Ki), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: 3, MaxAnswerTokens: 2500), ct).ConfigureAwait(false);
        if (result.Images.Count == 0)
        {
            return ToolResult.Error(result.Text.Length > 0 ? $"Keine Aufnahme entstanden: {result.Text}" : "Keine Aufnahme entstanden.");
        }

        // Nach Chatterbox auf der Grafikkarte ist die Chat-KI entladen: Antwort hier beenden. Bei Piper auch, die Aufnahme ist die Antwort.
        return new ToolResult(result.Text, result.Images, EndsTurn: true, result.Data);
    }

    /// <summary>Gewünschte Stimme, wenn es sie gibt; sonst die der KI; sonst die aus den Einstellungen.</summary>
    public string ChooseVoice(string wanted, KiProfile ki)
    {
        var voices = speech.Voices();
        if (wanted.Length > 0 && voices.FirstOrDefault(v => v.Ref.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                                          || v.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { } match)
        {
            return match.Ref;
        }

        var own = ki.Voice.Voice is { Length: > 0 } v ? v : defaultVoice();
        return voices.Any(x => x.Ref == own) ? own! : voices.FirstOrDefault()?.Ref ?? "";
    }
}
