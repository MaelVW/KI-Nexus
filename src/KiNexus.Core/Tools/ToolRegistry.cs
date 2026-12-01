using KiNexus.Core.Inference;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>Alle Tools der App. Welche in einem Chat geladen sind, steht beim Chat (<c>ChatRecord.Tools</c>).</summary>
public sealed class ToolRegistry(IEnumerable<ITool> tools)
{
    /// <summary>So oft darf die Hauptchat-KI in einer Antwort Tools aufrufen.</summary>
    public const int MaxRoundsPerAnswer = 4;

    public IReadOnlyList<ITool> All { get; } = [.. tools];

    public ITool? Find(string name) => All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Geht Tool-Nutzung mit dieser KI überhaupt? Null = ja, sonst der Grund.</summary>
    public static string? KiProblem(KiProfile ki) => ki.Engine == EngineKind.LlamaCpp
        ? null
        : "Tools gehen zurzeit nur mit KIs über llama.cpp (nicht über Ollama).";

    /// <summary>Die geladenen Tools, die mit dieser KI gehen.</summary>
    public IReadOnlyList<ITool> Usable(IEnumerable<string> loaded, KiProfile ki) => KiProblem(ki) is not null
        ? []
        : [.. loaded.Select(Find).OfType<ITool>().Where(t => t.Unavailable(ki) is null)];

    /// <summary>
    /// So sieht die Hauptchat-KI ein Tool: Name, ein Satz und nur das Feld „auftrag“.
    /// Die volle Anleitung kennt erst der Unter-Chat (spart Kontext).
    /// </summary>
    public static ToolDefinition MainDefinition(ITool tool) => new(tool.Name,
        tool.ShortDescription + " Schreib im Feld auftrag genau, was du brauchst, mit allen Details aus dem Gespräch.",
        ToolSchema.Object(("auftrag", "Was das Tool tun soll, in ganzen Sätzen.", true)));
}
