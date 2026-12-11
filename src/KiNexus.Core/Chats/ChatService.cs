using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Settings;
using KiNexus.Core.Tools;
using Microsoft.Extensions.Logging;

namespace KiNexus.Core.Chats;

/// <summary>Was während einer Frage passiert. Die Oberfläche zeigt es Schritt für Schritt an.</summary>
public abstract record ChatTurnEvent;

/// <summary>Die Frage ist gespeichert (mit Id und kopierten Bildern).</summary>
public sealed record UserMessageSaved(MessageRecord Message) : ChatTurnEvent;

/// <summary>Der Kontext ist geprüft. Wurde gekürzt, sagt WasTrimmed es.</summary>
public sealed record ContextPrepared(ContextPlan Plan) : ChatTurnEvent;

/// <summary>Ein neues Stück der Antwort.</summary>
public sealed record AnswerChunk(ChatChunk Chunk) : ChatTurnEvent;

/// <summary>Die Antwort ist gespeichert. Beim Abbrechen ohne Text ist Message null.</summary>
public sealed record AnswerSaved(MessageRecord? Message, bool Cancelled) : ChatTurnEvent;

/// <summary>Die KI ruft ein Tool auf (W1). Die Karte erscheint im Chat.</summary>
public sealed record ToolStarted(string Tool, string DisplayName, string Task) : ChatTurnEvent;

/// <summary>Ein Schritt im Unter-Chat des Tools.</summary>
public sealed record ToolProgressed(ToolStep Step) : ChatTurnEvent;

/// <summary>Das Tool ist fertig.</summary>
public sealed record ToolFinished(ToolRun Run) : ChatTurnEvent;

/// <summary>Fragt den Benutzer, z.B. bevor ein Tool eine Datei schreibt. True = erlaubt.</summary>
public delegate Task<bool> ToolConfirmation(string title, string message, string confirmText);

/// <summary>
/// Steuert eine Frage von Anfang bis Ende: speichern, Kontext prüfen, Antwort streamen, Antwort speichern.
/// An das Modell geht nur: Systemprompt, Verlauf und die neue Nachricht (Lektion 5).
/// </summary>
public sealed class ChatService(
    IChatRepository repository,
    EngineManager engines,
    AttachmentStore attachments,
    ISettingsService settings,
    ILogger<ChatService> logger,
    ToolRegistry? tools = null)
{
    private const int TitleMaxTokens = 24;

    /// <summary>Gelerntes Verhältnis Zeichen pro Token, pro Chat. Wird nach jeder Antwort genauer.</summary>
    private readonly ConcurrentDictionary<long, double> _charsPerToken = new();

    public Task<ChatRecord> CreateChatAsync(KiProfile? ki, bool think, CancellationToken ct) =>
        repository.CreateChatAsync(ki?.Id, think, ct);

    public Task<IReadOnlyList<ChatRecord>> ListChatsAsync(string? search, CancellationToken ct) => repository.ListChatsAsync(search, ct);

    public Task<ChatRecord?> GetChatAsync(long chatId, CancellationToken ct) => repository.GetChatAsync(chatId, ct);

    public Task<IReadOnlyList<MessageRecord>> GetMessagesAsync(long chatId, CancellationToken ct) => repository.GetMessagesAsync(chatId, ct);

    public Task<IReadOnlyList<ChatProject>> ListProjectsAsync(CancellationToken ct) => repository.ListProjectsAsync(ct);

    public Task<ChatProject> CreateProjectAsync(string name, CancellationToken ct) => repository.CreateProjectAsync(name, ct);

    public Task UpdateProjectAsync(ChatProject project, CancellationToken ct) => repository.UpdateProjectAsync(project, ct);

    public Task DeleteProjectAsync(long projectId, CancellationToken ct) => repository.DeleteProjectAsync(projectId, ct);

    public Task SetRatingAsync(long messageId, int? rating, CancellationToken ct) => repository.SetRatingAsync(messageId, rating, ct);

    public async Task<ChatRecord> UpdateChatAsync(ChatRecord chat, CancellationToken ct)
    {
        await repository.UpdateChatAsync(chat, ct).ConfigureAwait(false);
        return chat;
    }

    public async Task DeleteChatAsync(long chatId, CancellationToken ct)
    {
        await repository.DeleteChatAsync(chatId, ct).ConfigureAwait(false);
        attachments.DeleteChat(chatId);
        _charsPerToken.TryRemove(chatId, out _);
        logger.LogInformation("Chat {ChatId} gelöscht.", chatId);
    }

    /// <summary>Rückfrage für Tools (z.B. Datei schreiben). Ohne sie lehnen Tools alles ab, was nachfragen müsste.</summary>
    public ToolConfirmation? Confirm { get; set; }

    public ToolRegistry? Tools => tools;

    /// <summary>Neue Frage stellen.</summary>
    /// <param name="systemPromptSuffix">Zusatz zum Systemprompt nur für diese Frage, z.B. im Gespräch "Antworte kurz …".</param>
    public async IAsyncEnumerable<ChatTurnEvent> SendAsync(
        ChatRecord chat, KiProfile ki, string text, IReadOnlyList<string> imageFiles, bool think,
        IProgress<string>? progress, [EnumeratorCancellation] CancellationToken ct, string? systemPromptSuffix = null)
    {
        var history = await HistoryAsync(chat, ct).ConfigureAwait(false);
        var stored = imageFiles.Select(file => attachments.Store(chat.Id, file)).ToList();
        var user = await repository.AddMessageAsync(new MessageRecord
        {
            ChatId = chat.Id,
            Role = ChatRole.User,
            Content = text.Trim(),
            KiId = ki.Id,
            AttachmentPaths = stored,
        }, ct).ConfigureAwait(false);
        yield return new UserMessageSaved(user);

        await foreach (var turnEvent in AnswerAsync(chat, ki, history, user, think, progress, ct, systemPromptSuffix).ConfigureAwait(false))
        {
            yield return turnEvent;
        }
    }

    /// <summary>Die letzte Antwort neu erzeugen (Knopf "neu erzeugen").</summary>
    public async IAsyncEnumerable<ChatTurnEvent> RegenerateAsync(
        ChatRecord chat, KiProfile ki, bool think, IProgress<string>? progress, [EnumeratorCancellation] CancellationToken ct)
    {
        var messages = await repository.GetMessagesAsync(chat.Id, ct).ConfigureAwait(false);
        var lastUserIndex = LastUserIndex(messages);
        if (lastUserIndex < 0)
        {
            throw new InferenceException("Es gibt noch keine Frage, die man neu beantworten könnte.");
        }

        if (lastUserIndex + 1 < messages.Count)
        {
            await repository.DeleteMessagesFromAsync(chat.Id, messages[lastUserIndex + 1].Id, ct).ConfigureAwait(false);
        }

        var history = messages.Take(lastUserIndex).Where(m => m.Id > chat.SummaryUntil).Select(m => m.ToChatMessage()).ToList();
        await foreach (var turnEvent in AnswerAsync(chat, ki, history, messages[lastUserIndex], think, progress, ct).ConfigureAwait(false))
        {
            yield return turnEvent;
        }
    }

    /// <summary>Die letzte eigene Nachricht ändern und neu senden. Die alte Frage und ihre Antwort fallen weg.</summary>
    public async IAsyncEnumerable<ChatTurnEvent> EditLastUserMessageAsync(
        ChatRecord chat, KiProfile ki, string newText, bool think, IProgress<string>? progress, [EnumeratorCancellation] CancellationToken ct)
    {
        var messages = await repository.GetMessagesAsync(chat.Id, ct).ConfigureAwait(false);
        var lastUserIndex = LastUserIndex(messages);
        if (lastUserIndex < 0)
        {
            throw new InferenceException("Es gibt noch keine eigene Nachricht zum Bearbeiten.");
        }

        var images = messages[lastUserIndex].AttachmentPaths;
        await repository.DeleteMessagesFromAsync(chat.Id, messages[lastUserIndex].Id, ct).ConfigureAwait(false);
        await foreach (var turnEvent in SendAsync(chat, ki, newText, images, think, progress, ct).ConfigureAwait(false))
        {
            yield return turnEvent;
        }
    }

    /// <summary>
    /// Titel nach der ersten Antwort. Mit Modell: ohne Thinking, sehr kurz, abbrechbar (niedrige Priorität).
    /// Ist die Titel-Erzeugung aus oder klappt sie nicht: die ersten Wörter der Frage.
    /// </summary>
    public async Task<ChatRecord> CreateTitleAsync(ChatRecord chat, KiProfile ki, string question, string answer, CancellationToken ct)
    {
        string? title = null;
        if (settings.Current.BackgroundTasks.GenerateChatTitles)
        {
            title = await GenerateTitleAsync(ki, question, answer, ct).ConfigureAwait(false);
        }

        var updated = chat with { Title = title ?? ChatTitles.FromFirstWords(question) };
        await repository.UpdateChatAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    private async Task<string?> GenerateTitleAsync(KiProfile ki, string question, string answer, CancellationToken ct)
    {
        var request = new ChatRequest(ki, ChatTitles.BuildRequest(question, answer), Think: false, MaxTokens: TitleMaxTokens);
        var text = new StringBuilder();
        try
        {
            await foreach (var chunk in engines.StreamAsync(request, null, ct).ConfigureAwait(false))
            {
                text.Append(chunk.Text);
            }
        }
        catch (InferenceException ex)
        {
            logger.LogWarning(ex, "Titel konnte nicht erzeugt werden. Es gelten die ersten Wörter der Frage.");
            return null;
        }

        return ChatTitles.Clean(text.ToString());
    }

    private async IAsyncEnumerable<ChatTurnEvent> AnswerAsync(
        ChatRecord chat, KiProfile ki, IReadOnlyList<ChatMessage> history, MessageRecord question,
        bool think, IProgress<string>? progress, [EnumeratorCancellation] CancellationToken ct, string? systemPromptSuffix = null)
    {
        var p = ki.Parameters;

        // W1: geladene Tools. Die KI sieht nur Name, einen Satz und „auftrag“. Ihre Beschreibungen kosten auch Kontext.
        var usableTools = tools?.Usable(chat.Tools, ki) ?? [];
        var definitions = usableTools.Select(ToolRegistry.MainDefinition).ToList();
        var toolTokens = ContextOverview.EstimateTools(definitions, CharsPerToken(chat.Id));
        var plan = ContextBudget.Fit(SystemPromptFor(chat, ki, systemPromptSuffix), history, question.ToChatMessage(), p.ContextLength,
            ContextBudget.ReserveForAnswer(p.ContextLength, p.MaxTokens) + toolTokens, CharsPerToken(chat.Id));
        if (plan.WasTrimmed)
        {
            logger.LogInformation("Kontext voll: {Dropped} ältere Nachrichten im Chat {ChatId} weggelassen.", plan.DroppedMessages, chat.Id);
        }

        yield return new ContextPrepared(plan);

        var answer = new StringBuilder();
        var thinking = new StringBuilder();
        var thinkingTimer = new Stopwatch();
        long? thinkingMs = null;
        ChatStats? stats = null;
        var cancelled = false;

        var messages = plan.Messages.ToList();
        IReadOnlyList<MessageRecord>? previous = null;
        var runs = new List<ToolRun>();
        var images = new List<string>();
        var endsTurn = false;

        for (var round = 0; ; round++)
        {
            var offerTools = definitions.Count > 0 && round < ToolRegistry.MaxRoundsPerAnswer;
            IReadOnlyList<ToolCall> calls = [];
            var roundText = new StringBuilder();
            await using (var stream = engines.StreamAsync(new ChatRequest(ki, messages, think, Tools: offerTools ? definitions : null), progress, ct)
                             .GetAsyncEnumerator(ct))
            {
                while (true)
                {
                    try
                    {
                        if (!await stream.MoveNextAsync().ConfigureAwait(false))
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Stopp-Knopf, Esc, Strg + C oder "Entladen": Was schon da ist, wird gespeichert.
                        cancelled = true;
                        break;
                    }

                    var chunk = stream.Current;
                    if (chunk.ToolCalls is { Count: > 0 } toolCalls)
                    {
                        calls = toolCalls;
                        continue;
                    }

                    if (chunk.Thinking.Length > 0)
                    {
                        thinkingTimer.Start();
                        thinking.Append(chunk.Thinking);
                    }

                    if (chunk.Text.Length > 0)
                    {
                        thinkingMs ??= thinkingTimer.IsRunning ? thinkingTimer.ElapsedMilliseconds : null;
                        answer.Append(chunk.Text);
                        roundText.Append(chunk.Text);
                    }

                    stats = chunk.Stats ?? stats;
                    yield return new AnswerChunk(chunk);
                }
            }

            if (cancelled || calls.Count == 0)
            {
                break;
            }

            messages.Add(new ChatMessage(ChatRole.Assistant, roundText.ToString()) { ToolCalls = calls });
            previous ??= await repository.GetMessagesAsync(chat.Id, ct).ConfigureAwait(false);
            foreach (var call in calls)
            {
                var tool = usableTools.FirstOrDefault(t => t.Name == call.Name);
                var task = ReadTask(call.ArgumentsJson);
                if (tool is null)
                {
                    messages.Add(new ChatMessage(ChatRole.Tool, $"Das Tool \"{call.Name}\" ist nicht geladen.") { ToolCallId = call.Id });
                    continue;
                }

                yield return new ToolStarted(tool.Name, tool.DisplayName, task);
                var steps = new List<ToolStep>();
                var channel = System.Threading.Channels.Channel.CreateUnbounded<ToolStep>();
                var host = new ChatToolHost(engines, progress, Confirm, channel.Writer, () => settings.Current.Tools.ConfirmMode);
                var timer = Stopwatch.StartNew();
                var invocation = new ToolInvocation(chat.Id, ki, task,
                    [.. previous.SelectMany(m => m.ToolRuns).Concat(runs).Where(r => r.Tool == tool.Name)])
                {
                    UserImages = question.AttachmentPaths,
                    ChatMedia = [.. previous.SelectMany(m => m.AttachmentPaths), .. images],
                };
                var running = RunToolAsync(tool, invocation, host, channel.Writer, ct);
                await foreach (var step in channel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    steps.Add(step);
                    yield return new ToolProgressed(step);
                }

                var (result, subTokens, wasCancelled) = await running.ConfigureAwait(false);
                cancelled |= wasCancelled;
                var run = new ToolRun
                {
                    Tool = tool.Name,
                    DisplayName = tool.DisplayName,
                    Task = task,
                    Steps = steps,
                    Result = result.Text,
                    Failed = result.Failed,
                    SubTokens = subTokens,
                    DurationMs = timer.ElapsedMilliseconds,
                    Images = result.Images ?? [],
                    Data = result.Data ?? new Dictionary<string, string>(),
                };
                runs.Add(run);
                images.AddRange(run.Images);
                yield return new ToolFinished(run);
                messages.Add(new ChatMessage(ChatRole.Tool, result.Text) { ToolCallId = call.Id });
                if (result.EndsTurn && !result.Failed)
                {
                    endsTurn = true;
                    if (answer.Length > 0)
                    {
                        answer.Append("\n\n");
                    }

                    answer.Append(result.Text);
                    yield return new AnswerChunk(ChatChunk.FromText((answer.Length > result.Text.Length ? "\n\n" : "") + result.Text));
                }
            }

            if (endsTurn || cancelled)
            {
                break;
            }
        }

        thinkingMs ??= thinkingTimer.IsRunning ? thinkingTimer.ElapsedMilliseconds : null;
        if (answer.Length == 0 && thinking.Length == 0 && runs.Count == 0)
        {
            yield return new AnswerSaved(null, cancelled);
            yield break;
        }

        var saved = await repository.AddMessageAsync(new MessageRecord
        {
            ChatId = chat.Id,
            Role = ChatRole.Assistant,
            Content = answer.ToString(),
            Thinking = thinking.ToString(),
            ThinkingMs = thinkingMs,
            KiId = ki.Id,
            Engine = (stats?.Engine ?? ki.Engine) == EngineKind.Ollama ? "ollama" : "llamacpp",
            PromptTokens = stats?.PromptTokens,
            CompletionTokens = stats?.CompletionTokens,
            TokensPerSecond = stats?.TokensPerSecond,
            DurationMs = stats is null ? null : (long)stats.Duration.TotalMilliseconds,
            ContextTokens = stats?.ContextTokens is > 0 ? stats.ContextTokens : null,
            AttachmentPaths = images,
            ToolRuns = runs,
        }, CancellationToken.None).ConfigureAwait(false);

        LearnCharsPerToken(chat.Id, plan, saved);
        yield return new AnswerSaved(saved, cancelled);
    }

    /// <summary>Führt ein Tool aus. Fehler werden zum Ergebnis (die KI erfährt davon), Abbrechen wird gemeldet.</summary>
    private async Task<(ToolResult Result, int SubTokens, bool Cancelled)> RunToolAsync(ITool tool, ToolInvocation invocation, ChatToolHost host,
        System.Threading.Channels.ChannelWriter<ToolStep> steps, CancellationToken ct)
    {
        try
        {
            var result = await Task.Run(() => tool.RunAsync(invocation, host, ct), ct).ConfigureAwait(false);
            logger.LogInformation("Tool {Tool}: {Status}, {Tokens} Token im Unter-Chat.", tool.Name, result.Failed ? "Fehler" : "fertig", host.SubTokens);
            return (result, host.SubTokens, false);
        }
        catch (OperationCanceledException)
        {
            return (ToolResult.Error("Abgebrochen."), host.SubTokens, true);
        }
        catch (Exception ex) when (ex is InferenceException or InvalidOperationException or IOException or HttpRequestException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Tool {Tool} fehlgeschlagen.", tool.Name);
            return (ToolResult.Error($"Fehler im Tool {tool.DisplayName}: {ex.Message}"), host.SubTokens, false);
        }
        finally
        {
            steps.TryComplete();
        }
    }

    /// <summary>Liest „auftrag“ aus den Argumenten. Schreibt das Modell kein JSON, gilt der ganze Text.</summary>
    internal static string ReadTask(string argumentsJson)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var task = ToolSchema.GetText(document.RootElement, "auftrag");
            return task.Length > 0 ? task : argumentsJson;
        }
        catch (System.Text.Json.JsonException)
        {
            return argumentsJson;
        }
    }

    /// <summary>Systemprompt plus Zusatz, durch eine Leerzeile getrennt.</summary>
    internal static string WithSuffix(string systemPrompt, string? suffix) =>
        string.IsNullOrWhiteSpace(suffix) ? systemPrompt
        : string.IsNullOrWhiteSpace(systemPrompt) ? suffix.Trim()
        : systemPrompt.TrimEnd() + "\n\n" + suffix.Trim();

    /// <summary>Der Verlauf fürs Modell: ohne die Nachrichten, die schon in der Zusammenfassung stecken (C2).</summary>
    private async Task<List<ChatMessage>> HistoryAsync(ChatRecord chat, CancellationToken ct) =>
        (await repository.GetMessagesAsync(chat.Id, ct).ConfigureAwait(false)).Where(m => m.Id > chat.SummaryUntil).Select(m => m.ToChatMessage()).ToList();

    /// <summary>Systemprompt der KI, dazu die Zusammenfassung (falls komprimiert) und der Zusatz für diese Frage.</summary>
    internal static string SystemPromptFor(ChatRecord chat, KiProfile ki, string? suffix = null) =>
        WithSuffix(WithSuffix(ki.SystemPrompt, chat.IsCompacted ? Compaction.SummaryBlock(chat.Summary) : null), suffix);

    /// <summary>
    /// Was gerade im Kontext steckt (für die Seitenleiste, C1): Systemprompt, Zusammenfassung, Tools, Verlauf, Reserve.
    /// Rechnet mit dem gelernten Verhältnis Zeichen pro Token dieses Chats.
    /// </summary>
    public async Task<ContextBreakdown> DescribeContextAsync(ChatRecord chat, KiProfile ki, CancellationToken ct)
    {
        var messages = await repository.GetMessagesAsync(chat.Id, ct).ConfigureAwait(false);
        var definitions = (tools?.Usable(chat.Tools, ki) ?? []).Select(ToolRegistry.MainDefinition).ToList();
        return ContextOverview.Describe(chat, ki, messages, definitions, CharsPerToken(chat.Id));
    }

    /// <summary>
    /// Komprimieren (C2): Die aktuelle KI fasst die älteren Nachrichten zusammen. Die letzten <paramref name="keepMessages"/>
    /// Nachrichten bleiben wörtlich. Alles bleibt im Chat sichtbar, ans Modell geht aber nur noch die Zusammenfassung.
    /// </summary>
    public async Task<ChatRecord> CompactAsync(ChatRecord chat, KiProfile ki, IProgress<string>? progress, CancellationToken ct,
        int keepMessages = Compaction.DefaultKeepMessages)
    {
        var messages = await repository.GetMessagesAsync(chat.Id, ct).ConfigureAwait(false);
        var toSummarize = Compaction.Select(messages, chat.SummaryUntil, keepMessages);
        if (toSummarize.Count == 0)
        {
            throw new InferenceException("Es gibt noch nichts zum Komprimieren (zu wenige Nachrichten seit der letzten Zusammenfassung).");
        }

        var request = new ChatRequest(ki, Compaction.BuildRequest(chat.Summary, toSummarize, ki.Parameters.ContextLength),
            Think: false, MaxTokens: Compaction.MaxSummaryTokens);
        var text = new StringBuilder();
        await foreach (var chunk in engines.StreamAsync(request, progress, ct).ConfigureAwait(false))
        {
            text.Append(chunk.Text);
        }

        var summary = Compaction.Clean(text.ToString());
        if (summary.Length == 0)
        {
            throw new InferenceException("Die KI hat keine Zusammenfassung geschrieben. Versuch es nochmals.");
        }

        var updated = chat with { Summary = summary, SummaryUntil = toSummarize[^1].Id, UpdatedAt = DateTimeOffset.Now };
        await repository.UpdateChatAsync(updated, ct).ConfigureAwait(false);
        logger.LogInformation("Chat {ChatId} komprimiert: {Count} Nachrichten zusammengefasst.", chat.Id, toSummarize.Count);
        return updated;
    }

    /// <summary>Zusammenfassung verwerfen: Ab jetzt geht wieder der ganze Verlauf ans Modell (soweit Platz ist).</summary>
    public async Task<ChatRecord> ClearSummaryAsync(ChatRecord chat, CancellationToken ct)
    {
        var updated = chat with { Summary = "", SummaryUntil = 0 };
        await repository.UpdateChatAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    private static int LastUserIndex(IReadOnlyList<MessageRecord> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Role == ChatRole.User)
            {
                return i;
            }
        }

        return -1;
    }

    private double CharsPerToken(long chatId) =>
        _charsPerToken.TryGetValue(chatId, out var learned) ? learned : ContextBudget.DefaultCharsPerToken;

    /// <summary>
    /// Aus der echten Token-Zahl der Engine lernen, wie viele Zeichen ein Token in diesem Chat hat.
    /// 10 % Sicherheitsabstand, damit die Schätzung lieber zu hoch als zu tief liegt.
    /// </summary>
    private void LearnCharsPerToken(long chatId, ContextPlan plan, MessageRecord answer)
    {
        if (answer.ContextTokens is not int contextTokens)
        {
            return;
        }

        var images = plan.Messages.Sum(m => m.ImagePaths?.Count ?? 0);
        var textTokens = contextTokens - images * ContextBudget.TokensPerImage - (plan.Messages.Count + 1) * ContextBudget.TokensPerMessage;
        var characters = plan.Messages.Sum(m => m.Content.Length) + answer.Content.Length;
        if (textTokens > 50 && characters > 200)
        {
            _charsPerToken[chatId] = Math.Clamp(characters / (double)textTokens * 0.9, 2.0, 6.0);
        }
    }
}
