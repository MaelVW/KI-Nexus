using System.Text;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>Ein Agenten-Rezept: eine Anleitung in Markdown, wie die KI eine Aufgabe mit mehreren Tools erledigt.</summary>
/// <param name="Tools">Tools, die das Rezept braucht (Namen wie "websuche"). Nur ein Hinweis, geladen werden sie im +.</param>
public sealed record Recipe(string Id, string Name, string Description, IReadOnlyList<string> Tools, string Steps, string Path, bool BuiltIn);

/// <summary>
/// Agenten-Rezepte (Bauplan W2 „Skills“): Markdown-Dateien in <c>rezepte\</c> (mitgeliefert) und <c>data\rezepte\</c> (eigene).
/// Aufbau: <c># Name</c>, dann Zeilen <c>Beschreibung:</c> und <c>Tools:</c>, dann die Schritte.
/// Die Haupt-KI sieht nur Namen und Beschreibungen; die Schritte holt sie mit diesem Tool, wenn sie sie braucht.
/// </summary>
public sealed class RecipeTool(Func<IReadOnlyList<string>> folders) : ITool
{
    public string Name => "rezepte";

    public string DisplayName => "Rezepte";

    public string ShortDescription
    {
        get
        {
            var recipes = LoadAll();
            return recipes.Count == 0
                ? "Gespeicherte Abläufe (Rezepte). Noch keine vorhanden."
                : "Gespeicherte Abläufe. Wenn eine Bitte zu einem Rezept passt, zuerst mit dem Namen des Rezepts aufrufen, dann die Schritte befolgen. Rezepte: "
                  + string.Join("; ", recipes.Select(r => $"{r.Name} ({r.Description})"));
        }
    }

    public string? Unavailable(KiProfile ki) => null;

    public Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var recipes = LoadAll();
        var recipe = Find(recipes, invocation.Task);
        if (recipe is null)
        {
            return Task.FromResult(ToolResult.Error(recipes.Count == 0
                ? "Es gibt noch keine Rezepte."
                : $"Kein Rezept passt zu „{invocation.Task}“. Vorhanden: {string.Join(", ", recipes.Select(r => r.Name))}."));
        }

        host.Report(new ToolStep("hinweis", $"Rezept „{recipe.Name}“"));
        var text = new StringBuilder($"Rezept „{recipe.Name}“. Befolge diese Schritte der Reihe nach, mit deinen Tools:\n\n{recipe.Steps.Trim()}");
        if (recipe.Tools.Count > 0)
        {
            text.Append($"\n\nDas Rezept braucht diese Tools: {string.Join(", ", recipe.Tools)}. "
                + "Fehlt dir eines, sag dem Benutzer, er soll es im + einschalten, oder mach ohne es, so gut es geht.");
        }

        return Task.FromResult(new ToolResult(text.ToString()));
    }

    public IReadOnlyList<Recipe> LoadAll()
    {
        var all = new Dictionary<string, Recipe>(StringComparer.OrdinalIgnoreCase);
        var list = folders();
        for (var i = 0; i < list.Count; i++)
        {
            if (!Directory.Exists(list[i]))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(list[i], "*.md").Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var recipe = Parse(File.ReadAllText(file), file, builtIn: i == 0);
                    all[recipe.Id] = recipe; // eigene (spätere Ordner) ersetzen mitgelieferte mit gleichem Namen
                }
                catch (IOException)
                {
                }
            }
        }

        return [.. all.Values.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static Recipe Parse(string markdown, string path, bool builtIn)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var description = "";
        var tools = new List<string>();
        var steps = new StringBuilder();
        var head = true;
        foreach (var raw in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (head && line.StartsWith("# ", StringComparison.Ordinal))
            {
                name = line[2..].Trim();
            }
            else if (head && line.StartsWith("Beschreibung:", StringComparison.OrdinalIgnoreCase))
            {
                description = line["Beschreibung:".Length..].Trim();
            }
            else if (head && line.StartsWith("Tools:", StringComparison.OrdinalIgnoreCase))
            {
                tools.AddRange(line["Tools:".Length..].Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.ToLowerInvariant()));
            }
            else if (head && line.Length == 0)
            {
                continue;
            }
            else
            {
                head = false;
                steps.Append(line).Append('\n');
            }
        }

        return new Recipe(System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), name, description, tools, steps.ToString().Trim(), path, builtIn);
    }

    /// <summary>Genauer Name zuerst, sonst das Rezept, dessen Name im Auftrag vorkommt.</summary>
    public static Recipe? Find(IReadOnlyList<Recipe> recipes, string task)
    {
        var text = task.Trim().Trim('„', '“', '"', '.');
        return recipes.FirstOrDefault(r => string.Equals(r.Name, text, StringComparison.CurrentCultureIgnoreCase) || string.Equals(r.Id, text, StringComparison.OrdinalIgnoreCase))
            ?? recipes.OrderByDescending(r => r.Name.Length).FirstOrDefault(r => task.Contains(r.Name, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Vorlage für ein neues eigenes Rezept.</summary>
    public static string Template(string name) => $"""
        # {name}
        Beschreibung: Ein Satz, wofür das Rezept ist.
        Tools: websuche, dateien

        1. Erster Schritt, z.B. „Suche mit der Websuche nach …“.
        2. Zweiter Schritt, z.B. „Fasse die drei besten Quellen kurz zusammen“.
        3. Am Ende: „Speichere das Ergebnis mit dem Tool Dateien als Markdown im Arbeitsordner“.
        """;
}
