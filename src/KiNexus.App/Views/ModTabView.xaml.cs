using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KiNexus.App.ViewModels;
using KiNexus.Core.Mods;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace KiNexus.App.Views;

/// <summary>
/// Zeigt den Reiter einer Erweiterung. Die Dateien liefert diese Ansicht selbst aus (nur aus dem Erweiterungsordner).
/// Ohne Recht "netz" sperrt eine Content-Security-Policy alle fremden Adressen (auch fetch und WebSocket).
/// </summary>
public partial class ModTabView : UserControl
{
    /// <summary>Ohne "netz": nur eigene Dateien, Inline-Skripte und data:/blob: (z.B. Bilder aus Canvas).</summary>
    private const string OfflinePolicy =
        "default-src 'self' 'unsafe-inline' 'unsafe-eval' data: blob:; connect-src 'self' data: blob:; form-action 'self'";

    private ModTabViewModel? _shown;
    private WebView2? _web;

    public ModTabView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        // WPF zeigt alle Erweiterungs-Reiter mit derselben Ansicht: Beim Wechsel die Seite der anderen Erweiterung laden.
        DataContextChanged += async (_, _) =>
        {
            if (IsLoaded)
            {
                await StartAsync();
            }
        };
        Unloaded += (_, _) => Reset();
    }

    private void Reset()
    {
        if (_web is not null)
        {
            Root.Children.Remove(_web);
            _web.Dispose();
            _web = null;
        }

        _shown = null;
        Status.Text = "Erweiterung wird geladen …";
        Status.Visibility = Visibility.Visible;
    }

    private async Task StartAsync()
    {
        if (DataContext is not ModTabViewModel vm || vm == _shown)
        {
            return;
        }

        Reset();
        _shown = vm;
        var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x08, 0x08, 0x0D) };
        System.Windows.Automation.AutomationProperties.SetName(web, vm.Mod.Name);
        Root.Children.Insert(0, web);
        _web = web;
        try
        {
            Directory.CreateDirectory(vm.ProfileFolder);
            var environment = await CoreWebView2Environment.CreateAsync(null, vm.ProfileFolder);
            await web.EnsureCoreWebView2Async(environment);
            if (_web != web)
            {
                return;
            }

            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            var origin = $"https://{vm.Host}/";
            var online = vm.Mod.Allows("netz");

            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                var uri = e.Request.Uri;
                if (uri.StartsWith(origin, StringComparison.OrdinalIgnoreCase))
                {
                    e.Response = Serve(environment, vm.Mod, new Uri(uri).AbsolutePath, online);
                }
                else if (!online && !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
                {
                    e.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                }
            };

            // Die Seite bleibt immer im eigenen Ordner: keine fremden Seiten, keine neuen Fenster.
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith(origin, StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                }
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NavigationCompleted += (_, _) => Status.Visibility = Visibility.Collapsed;
            core.WebMessageReceived += async (_, e) =>
            {
                JsonObject? message;
                try
                {
                    message = JsonNode.Parse(e.WebMessageAsJson) as JsonObject;
                }
                catch (System.Text.Json.JsonException)
                {
                    return;
                }

                if (message is not null)
                {
                    await vm.HandleAsync(message, reply => Dispatcher.BeginInvoke(() => Post(core, reply)));
                }
            };
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript(AccentHex()));
            web.Source = new Uri(origin + vm.Mod.Entry);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException
                                       or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Status.Text = $"Die Erweiterung «{vm.Mod.Name}» konnte nicht starten: {ex.Message}";
        }
    }

    private static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment environment, ModInfo mod, string path, bool online)
    {
        var relative = Uri.UnescapeDataString(path).TrimStart('/');
        if (relative.Length == 0)
        {
            relative = mod.Entry;
        }

        var file = ModLoader.ResolveInside(mod.Folder, relative);
        if (file is null || !File.Exists(file))
        {
            return environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        }

        try
        {
            var headers = $"Content-Type: {ContentType(file)}\r\nCache-Control: no-cache";
            if (!online)
            {
                headers += $"\r\nContent-Security-Policy: {OfflinePolicy}";
            }

            return environment.CreateWebResourceResponse(new MemoryStream(File.ReadAllBytes(file)), 200, "OK", headers);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return environment.CreateWebResourceResponse(null, 500, "Error", "");
        }
    }

    private static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".txt" or ".md" => "text/plain; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        ".mp4" => "video/mp4",
        ".wasm" => "application/wasm",
        ".glb" => "model/gltf-binary",
        _ => "application/octet-stream",
    };

    /// <summary>Stellt window.KiNexus bereit: jede Funktion schickt eine Anfrage und gibt ein Promise zurück.</summary>
    private static string BridgeScript(string accent) => $$"""
        (() => {
          if (!window.chrome || !window.chrome.webview) return;
          let next = 1;
          const waiting = new Map();
          window.chrome.webview.addEventListener('message', e => {
            const m = e.data;
            if (!m || m.typ !== 'antwort' || !waiting.has(m.nr)) return;
            const p = waiting.get(m.nr);
            waiting.delete(m.nr);
            if (m.ok) p.resolve(m.wert); else p.reject(new Error(m.fehler));
          });
          const ask = (typ, data) => new Promise((resolve, reject) => {
            const nr = next++;
            waiting.set(nr, { resolve, reject });
            window.chrome.webview.postMessage(Object.assign({ typ, nr }, data || {}));
          });
          window.KiNexus = Object.freeze({
            akzent: '{{accent}}',
            info: () => ask('info'),
            einstellungen: () => ask('einstellungen'),
            lesen: datei => ask('lesen', { datei }),
            schreiben: (datei, text) => ask('schreiben', { datei, text }),
            ki: (text, system) => ask('ki', { text, system }),
            dateiOeffnen: () => ask('dateiOeffnen'),
            dateiSpeichern: (name, text) => ask('dateiSpeichern', { name, text }),
          });
        })();
        """;

    /// <summary>Antwort an die Seite. Ist die Seite schon zu, wird sie verworfen.</summary>
    private static void Post(CoreWebView2 core, JsonObject reply)
    {
        try
        {
            core.PostWebMessageAsJson(reply.ToJsonString());
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // Seite oder WebView2 schon geschlossen.
        }
    }

    private static string AccentHex() =>
        Application.Current.TryFindResource("Brush.Accent") is SolidColorBrush brush
            ? $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}"
            : "#A78BFA";
}
