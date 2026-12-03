using System.IO;
using System.Net;
using System.Windows;
using Markdig;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace KiNexus.App.Services;

/// <summary>
/// Macht aus einem exportierten Chat (Markdown mit Medienordner) ein PDF: Markdown → HTML, in einem unsichtbaren
/// WebView2 laden (ohne Skripte, ohne Internet) und mit dem Druck von Edge als PDF speichern.
/// </summary>
public static class ChatPdfPrinter
{
    private const string Style = """
        body { font-family: 'Segoe UI', sans-serif; font-size: 11pt; line-height: 1.5; color: #1b1b1f; margin: 0; }
        h1 { font-size: 20pt; margin: 0 0 4pt; }
        h3 { font-size: 11pt; color: #5a5a66; margin: 14pt 0 4pt; }
        hr { border: none; border-top: 1px solid #d8d8e0; margin: 14pt 0 0; }
        img { max-width: 100%; max-height: 520px; border-radius: 6px; }
        pre { background: #f3f3f6; padding: 8pt; border-radius: 6px; white-space: pre-wrap; font-size: 9.5pt; }
        code { font-family: 'Cascadia Mono', Consolas, monospace; }
        blockquote { color: #5a5a66; border-left: 3px solid #c9c9d6; margin: 6pt 0; padding: 0 0 0 10pt; }
        table { border-collapse: collapse; } td, th { border: 1px solid #d8d8e0; padding: 3pt 6pt; }
        """;

    public static string ToHtml(string markdown, string title)
    {
        var pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
        return $"""
            <!DOCTYPE html>
            <html lang="de"><head><meta charset="utf-8"><title>{WebUtility.HtmlEncode(title)}</title>
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src file: data:; style-src 'unsafe-inline'">
            <style>{Style}</style></head>
            <body>{Markdig.Markdown.ToHtml(markdown, pipeline)}</body></html>
            """;
    }

    public static async Task PrintAsync(string markdownPath, string pdfPath, string title)
    {
        var htmlPath = Path.ChangeExtension(markdownPath, ".html");
        await File.WriteAllTextAsync(htmlPath, ToHtml(await File.ReadAllTextAsync(markdownPath), title));

        var web = new WebView2();
        var window = new Window
        {
            Width = 900,
            Height = 1200,
            Left = -20000,
            Top = -20000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Content = web,
        };
        window.Show();
        try
        {
            var profile = Path.Combine(Path.GetTempPath(), "KiNexus", "webview-export");
            var environment = await CoreWebView2Environment.CreateAsync(null, profile);
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            core.Settings.IsScriptEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            var folder = new Uri(Path.GetDirectoryName(Path.GetFullPath(htmlPath))! + Path.DirectorySeparatorChar).AbsoluteUri;
            core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            core.Navigate(new Uri(Path.GetFullPath(htmlPath)).AbsoluteUri);
            if (await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(30))) != loaded.Task || !loaded.Task.Result)
            {
                throw new InvalidOperationException("Die Seite für das PDF liess sich nicht laden.");
            }

            var settings = environment.CreatePrintSettings();
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            settings.MarginTop = settings.MarginBottom = 0.6;
            settings.MarginLeft = settings.MarginRight = 0.7;
            if (!await core.PrintToPdfAsync(Path.GetFullPath(pdfPath), settings))
            {
                throw new InvalidOperationException("Das PDF liess sich nicht schreiben (ist die Datei noch offen?).");
            }
        }
        finally
        {
            window.Close();
            web.Dispose();
        }
    }
}
