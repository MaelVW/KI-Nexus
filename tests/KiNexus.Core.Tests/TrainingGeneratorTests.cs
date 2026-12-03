using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Training;

namespace KiNexus.Core.Tests;

public sealed class TrainingGeneratorTests
{
    private static readonly KiProfile Ki = new() { Id = "schreiber" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Json(params (string Q, string A)[] items) =>
        "{\"beispiele\":[" + string.Join(",", items.Select(i => $"{{\"frage\":\"{i.Q}\",\"antwort\":\"{i.A}\"}}")) + "]}";

    private static TrainingGeneratorRequest Request(int count, TrainingSource source = TrainingSource.Description,
        IReadOnlyList<TrainingExample>? existing = null) =>
        new(source, "Sie heisst Nexi.", ["Teil A", "Teil B"], existing ?? [], count, "Schweizerdeutsch", "Du bist Nexi.");

    [Fact]
    public async Task Generate_WorksInParts_DropsDuplicatesAndEmpty_AndPassesSchema()
    {
        var calls = new List<ChatRequest>();
        var answers = new Queue<string>([
            Json(("Wie heisst du?", "Nexi."), ("Wer bist du?", "Ich bin Nexi."), ("", "leer")),
            "<think>…</think>```json\n" + Json(("wie heisst du", "Doppelt."), ("Was kannst du?", "Helfen.")) + "\n```",
        ]);
        var progress = new List<TrainingGeneratorProgress>();

        var result = await TrainingDataGenerator.GenerateAsync(Request(12), Ki, (request, _) =>
        {
            calls.Add(request);
            return Task.FromResult(answers.Count > 0 ? answers.Dequeue() : "{}");
        }, new SyncProgress<TrainingGeneratorProgress>(progress.Add), Ct);

        Assert.Equal(["Wie heisst du?", "Wer bist du?", "Was kannst du?"], result.Select(e => e.Question));
        Assert.All(result, e => Assert.Equal("Du bist Nexi.", e.System));
        Assert.Equal(2, calls.Count);
        Assert.NotNull(calls[0].ResponseSchema);
        Assert.Contains("Wie heisst du?", calls[1].Messages[1].Content, StringComparison.Ordinal); // „gibt es schon“
        Assert.Equal(1, progress[0].Empty);
        Assert.Equal(1, progress[1].Duplicates);
    }

    [Fact]
    public async Task Generate_SkipsBrokenPart_AndReadsLinesWithoutSchema()
    {
        var answers = new Queue<string>(["kein json, sorry", "{\"frage\":\"Hoi?\",\"antwort\":\"Hoi!\"}\n{\"question\":\"Und?\",\"answer\":\"Gut.\"}"]);
        var result = await TrainingDataGenerator.GenerateAsync(Request(20), Ki, (_, _) => Task.FromResult(answers.Dequeue()), null, Ct);

        Assert.Equal(["Hoi?", "Und?"], result.Select(e => e.Question));
    }

    [Fact]
    public async Task Generate_StopsWhenCancelled()
    {
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TrainingDataGenerator.GenerateAsync(Request(30), Ki, (_, _) =>
        {
            cancel.Cancel();
            return Task.FromResult(Json(("A?", "a")));
        }, null, cancel.Token));
    }

    [Fact]
    public void BuildMessages_UsesTextPartsInTurn_AndImproveShowsExisting()
    {
        var text = TrainingDataGenerator.BuildMessages(Request(20, TrainingSource.Text), 1, 10, []);
        Assert.Contains("Teil B", text[1].Content, StringComparison.Ordinal);

        var improve = TrainingDataGenerator.BuildMessages(Request(5, TrainingSource.Improve, [new TrainingExample("Alt?", "Alte Antwort")]), 0, 5, []);
        Assert.Contains("Alte Antwort", improve[1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Normalize_And_SplitText()
    {
        Assert.Equal("wie heisst du", TrainingDataGenerator.Normalize("  Wie heisst   du?! "));
        var parts = TrainingDataGenerator.SplitText(new string('a', 2000) + "\n\n" + new string('b', 2000) + "\n\n" + "c", 3000);
        Assert.Equal(2, parts.Count);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
