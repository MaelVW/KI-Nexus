using System.Globalization;
using System.Text;
using KiNexus.Core.Kis;

namespace KiNexus.Core.Tools;

/// <summary>Ein Suchtreffer.</summary>
public sealed record SearchHit(string Title, string Url, string Snippet);

/// <summary>Ein Suchanbieter (T1). Zuerst DuckDuckGo, später SearXNG (Einstellungen → Tools).</summary>
public interface ISearchProvider
{
    string Name { get; }

    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct);
}

/// <summary>Eine gelesene Webseite als reiner Text.</summary>
public sealed record WebPage(string Url, string Title, string Text);

/// <summary>Liest eine Webseite und macht daraus Text (ohne Skripte, Menüs, Werbung).</summary>
public interface IWebPageReader
{
    Task<WebPage> ReadAsync(string url, CancellationToken ct);
}

/// <summary>
/// T1 Websuche: Der Unter-Chat sucht (mehrmals, wenn nötig), liest die besten Seiten und schreibt eine kurze Antwort mit Quellen.
/// Das Internet gibt es nur in diesem Tool. llama-server bleibt offline.
/// </summary>
public sealed class WebSearchTool(Func<ISearchProvider> provider, IWebPageReader reader, Func<int> maxSteps) : ITool
{
    public const int MaxHits = 8;
    public const int MaxPageChars = 10_000;

    public string Name => "websuche";

    public string DisplayName => "Websuche";

    public string ShortDescription => "Sucht im Internet und liest Webseiten, für aktuelle oder unbekannte Fakten (auch mehrere Fragen auf einmal).";

    public string? Unavailable(KiProfile ki) => null;

    public static string Instructions(DateTime today) => string.Create(CultureInfo.InvariantCulture, $"""
        Du recherchierst im Internet für eine andere KI. Heute ist der {today:d. M. yyyy}.
        Werkzeuge:
        - suchen(anfrage): liefert bis zu {MaxHits} Treffer mit Titel, Link und Ausschnitt.
        - seite_lesen(link): liefert den Text einer Webseite.
        Vorgehen:
        1. Zerlege den Auftrag in einzelne Fragen und suche jede gezielt (kurze Suchbegriffe; für Technik oft auf Englisch).
        2. Lies die 1 bis 3 besten Seiten, wenn die Ausschnitte nicht reichen. Bevorzuge offizielle Seiten und aktuelle Quellen.
        3. Hör auf, sobald du die Antwort hast.
        Antwort (ohne Werkzeug): auf Deutsch, knapp (höchstens etwa 200 Wörter), nur Fakten aus den Quellen.
        Wenn etwas unklar oder widersprüchlich ist, sag es. Erfinde nichts.
        Am Ende eine Zeile "Quellen:" und die benutzten Links als Liste.
        """);

    public async Task<ToolResult> RunAsync(ToolInvocation invocation, IToolHost host, CancellationToken ct)
    {
        var search = provider();
        host.Report(new ToolStep("hinweis", $"Suche über {search.Name}"));
        var tools = new List<SubTool>
        {
            new("suchen", "Sucht im Internet. Liefert Titel, Link und Ausschnitt.",
                ToolSchema.Object(("anfrage", "Suchbegriffe", true)),
                async (args, token) =>
                {
                    var hits = await search.SearchAsync(ToolSchema.GetText(args, "anfrage"), MaxHits, token).ConfigureAwait(false);
                    return new SubToolOutput(FormatHits(hits));
                }),
            new("seite_lesen", "Liest eine Webseite und gibt ihren Text zurück.",
                ToolSchema.Object(("link", "Vollständige Adresse (https://…)", true)),
                async (args, token) =>
                {
                    var page = await reader.ReadAsync(ToolSchema.GetText(args, "link"), token).ConfigureAwait(false);
                    var text = page.Text.Length > MaxPageChars ? page.Text[..MaxPageChars] + "\n[… gekürzt]" : page.Text;
                    return new SubToolOutput($"Titel: {page.Title}\nLink: {page.Url}\n\n{text}");
                }),
        };

        var result = await SubAgent.RunAsync(invocation.Ki, Instructions(DateTime.Now), invocation.Task, tools, host,
            new SubAgentLimits(MaxSteps: maxSteps(), MaxToolResultChars: MaxPageChars + 500), ct).ConfigureAwait(false);
        return result.Text.Length == 0
            ? ToolResult.Error("Die Websuche hat kein Ergebnis geliefert.")
            : new ToolResult(result.Text);
    }

    internal static string FormatHits(IReadOnlyList<SearchHit> hits)
    {
        if (hits.Count == 0)
        {
            return "Keine Treffer. Versuch andere Suchbegriffe.";
        }

        var text = new StringBuilder();
        for (var i = 0; i < hits.Count; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"{i + 1}. {hits[i].Title}\n   {hits[i].Url}\n   {hits[i].Snippet}\n");
        }

        return text.ToString();
    }
}
