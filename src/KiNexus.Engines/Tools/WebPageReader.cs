using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using KiNexus.Core.Tools;

namespace KiNexus.Engines.Tools;

/// <summary>
/// Liest Webseiten für die Websuche (T1). Nur http/https, höchstens 2 MB, nur Text und HTML.
/// Adressen im eigenen Netz (localhost, 192.168.…, 10.…) sind gesperrt: Die KI soll nicht an llama-server,
/// Open WebUI oder den Router kommen.
/// </summary>
public sealed class WebPageReader(HttpClient http) : IWebPageReader
{
    public const int MaxBytes = 2 * 1024 * 1024;

    public async Task<WebPage> ReadAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("Nur vollständige Adressen mit http:// oder https:// gehen.");
        }

        // Weiterleitungen selbst folgen (der HttpClient hat AllowAutoRedirect = false) und jede Adresse prüfen.
        HttpResponseMessage response;
        for (var hop = 0; ; hop++)
        {
            await EnsurePublicAsync(uri, ct).ConfigureAwait(false);
            response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is < 300 or > 399 || response.Headers.Location is not { } location)
            {
                break;
            }

            response.Dispose();
            if (hop >= 5)
            {
                throw new InvalidOperationException("Zu viele Weiterleitungen.");
            }

            uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (uri.Scheme is not ("http" or "https"))
            {
                throw new InvalidOperationException("Die Seite leitet auf eine Adresse ohne http(s) weiter.");
            }
        }

        using var _ = response;
        response.EnsureSuccessStatusCode();
        var type = response.Content.Headers.ContentType?.MediaType ?? "text/html";
        if (!type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && !type.Contains("html", StringComparison.OrdinalIgnoreCase)
            && !type.Contains("json", StringComparison.OrdinalIgnoreCase) && !type.Contains("xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Das ist keine Textseite ({type}). PDFs und Bilder kann die Websuche noch nicht lesen.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0 && buffer.Length < MaxBytes)
        {
            buffer.Write(chunk, 0, read);
        }

        var encoding = Encoding.UTF8;
        if (response.Content.Headers.ContentType?.CharSet is { Length: > 0 } charset)
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim('"'));
            }
            catch (ArgumentException)
            {
                // Unbekannter Zeichensatz: UTF-8.
            }
        }

        var html = encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        var finalUrl = uri.ToString();
        return type.Contains("html", StringComparison.OrdinalIgnoreCase)
            ? new WebPage(finalUrl, HtmlText.Title(html), HtmlText.ToText(html))
            : new WebPage(finalUrl, "", html);
    }

    /// <summary>Wirft, wenn die Adresse auf dieses Gerät oder ins eigene Netz zeigt.</summary>
    internal static async Task EnsurePublicAsync(Uri uri, CancellationToken ct)
    {
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Adressen auf diesem Gerät (localhost) sind für die Websuche gesperrt.");
        }

        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(uri.Host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(uri.Host, ct).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            throw new InvalidOperationException($"Die Adresse {uri.Host} gibt es nicht (oder kein Internet).");
        }

        if (addresses.Any(IsPrivate))
        {
            throw new InvalidOperationException("Adressen im eigenen Netz (z.B. 192.168.…) sind für die Websuche gesperrt.");
        }
    }

    internal static bool IsPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
        }

        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || b[0] == 0
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }
}

/// <summary>Macht aus HTML lesbaren Text (für die KI).</summary>
public static partial class HtmlText
{
    public static string Title(string html) =>
        TitleTag().Match(html) is { Success: true } m ? Clean(m.Groups[1].Value) : "";

    public static string ToText(string html)
    {
        // Teile ohne Inhalt weg: Skripte, Stile, Menüs, Kopf- und Fusszeilen, Formulare.
        var text = Noise().Replace(html, " ");
        text = Comment().Replace(text, " ");

        // Blöcke werden zu Zeilen, Listenpunkte bekommen einen Strich.
        text = ListItem().Replace(text, "\n- ");
        text = Heading().Replace(text, "\n\n## ");
        text = Block().Replace(text, "\n");
        text = Tag().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);

        var lines = text.Split('\n')
            .Select(l => Spaces().Replace(l, " ").Trim())
            .Where(l => l.Length > 0 && l != "-");
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    /// <summary>Für kurze Stücke (Titel, Ausschnitte): ohne Tags, eine Zeile.</summary>
    public static string Clean(string html) => Spaces().Replace(WebUtility.HtmlDecode(Tag().Replace(html, " ")), " ").Trim();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"<(script|style|noscript|svg|nav|header|footer|aside|form|iframe|template|head)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();

    [GeneratedRegex(@"<h[1-6]\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Heading();

    [GeneratedRegex(@"<(br|/p|/div|/tr|/h[1-6]|/li|/ul|/ol|/table|/section|/article|p|div|tr|table|section|article)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Block();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t\r\f\v ]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
