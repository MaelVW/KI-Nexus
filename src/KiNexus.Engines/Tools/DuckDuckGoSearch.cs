using System.Net;
using System.Text.RegularExpressions;
using KiNexus.Core.Tools;

namespace KiNexus.Engines.Tools;

/// <summary>
/// Websuche über DuckDuckGo (T1, Entscheid von Mael): die einfache HTML-Seite, ohne Konto und ohne Schlüssel.
/// Nur die Suchbegriffe gehen ins Internet. Bei sehr vielen Anfragen kann DuckDuckGo bremsen (dann kommt eine Meldung).
/// </summary>
public sealed partial class DuckDuckGoSearch(HttpClient http) : ISearchProvider
{
    public static readonly Uri Endpoint = new("https://html.duckduckgo.com/html/");

    public string Name => "DuckDuckGo";

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new FormUrlEncodedContent([new("q", query.Trim()), new("kl", "ch-de")]),
        };
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or (HttpStatusCode)202)
        {
            throw new InvalidOperationException("DuckDuckGo bremst gerade (zu viele Suchen). In einer Minute nochmals versuchen.");
        }

        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), maxResults);
    }

    /// <summary>Liest die Treffer aus der HTML-Seite (Links der Form //duckduckgo.com/l/?uddg=…).</summary>
    public static IReadOnlyList<SearchHit> Parse(string html, int maxResults)
    {
        var hits = new List<SearchHit>();
        var snippets = Snippet().Matches(html).Select(m => HtmlText.Clean(m.Groups[1].Value)).ToList();
        var index = 0;
        foreach (Match link in ResultLink().Matches(html))
        {
            var url = DecodeLink(WebUtility.HtmlDecode(link.Groups[1].Value));
            var title = HtmlText.Clean(link.Groups[2].Value);
            var snippet = index < snippets.Count ? snippets[index] : "";
            index++;
            if (url is null || url.Contains("duckduckgo.com/y.js", StringComparison.Ordinal) || hits.Any(h => h.Url == url))
            {
                continue; // Werbung oder doppelt
            }

            hits.Add(new SearchHit(title, url, snippet));
            if (hits.Count >= maxResults)
            {
                break;
            }
        }

        return hits;
    }

    private static string? DecodeLink(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            href = "https:" + href;
        }

        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath == "/l/")
        {
            var target = uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0] == "uddg");
            return target is { Length: 2 } ? Uri.UnescapeDataString(target[1]) : null;
        }

        return uri.Scheme is "http" or "https" ? uri.ToString() : null;
    }

    [GeneratedRegex("""<a[^>]*class="result__a"[^>]*href="([^"]+)"[^>]*>(.*?)</a>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ResultLink();

    [GeneratedRegex("""<a[^>]*class="result__snippet"[^>]*>(.*?)</a>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Snippet();
}
