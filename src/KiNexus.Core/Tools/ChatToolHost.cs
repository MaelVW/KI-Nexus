using System.Runtime.CompilerServices;
using System.Threading.Channels;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;

namespace KiNexus.Core.Tools;

/// <summary>
/// Was ein Tool im Chat bekommt: die Engine (für den Unter-Chat), die Rückfrage an den Benutzer
/// und einen Kanal für die Schritte der Tool-Karte. Zählt die Token im Unter-Chat.
/// </summary>
public sealed class ChatToolHost(EngineManager engines, IProgress<string>? progress, ToolConfirmation? confirm, ChannelWriter<ToolStep> steps,
    Func<string>? confirmMode = null) : IToolHost
{
    private int _subTokens;

    /// <summary>Summe der Token aller Anfragen im Unter-Chat (Prompt + Antwort).</summary>
    public int SubTokens => _subTokens;

    public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var chunk in engines.StreamAsync(request, progress, ct).ConfigureAwait(false))
        {
            if (chunk.Stats is { } stats)
            {
                Interlocked.Add(ref _subTokens, stats.PromptTokens + stats.CompletionTokens);
            }

            yield return chunk;
        }
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        ConfirmAsync(title, message, confirmText, ConfirmRisk.High);

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, ConfirmRisk risk)
    {
        if (ConfirmModes.AutoAllows(confirmMode?.Invoke(), risk))
        {
            Report(new ToolStep("auto", $"Ohne Nachfrage erlaubt: {title.TrimEnd('?')}"));
            return Task.FromResult(true);
        }

        return confirm is null ? Task.FromResult(false) : confirm(title, message, confirmText);
    }

    public void Report(ToolStep step) => steps.TryWrite(step);
}
