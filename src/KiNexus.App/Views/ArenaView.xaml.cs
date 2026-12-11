using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KiNexus.App.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace KiNexus.App.Views;

/// <summary>Zeigt die Arena-Seite. Lädt WebView2 erst, wenn der Tab das erste Mal sichtbar wird.</summary>
public partial class ArenaView : UserControl
{
    private const string Host = "arena.kinexus";
    private bool _started;

    public ArenaView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
    }

    private async Task StartAsync()
    {
        if (_started || DataContext is not ArenaViewModel vm)
        {
            return;
        }

        _started = true;
        try
        {
            if (!File.Exists(Path.Combine(vm.WebFolder, "index.html")))
            {
                Status.Text = $"Die Arena-Dateien fehlen: {vm.WebFolder}";
                return;
            }

            Directory.CreateDirectory(vm.ProfileFolder);
            var environment = await CoreWebView2Environment.CreateAsync(null, vm.ProfileFolder);
            await Web.EnsureCoreWebView2Async(environment);
            var core = Web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, vm.WebFolder, CoreWebView2HostResourceAccessKind.Deny);
            // Nur die eigene Seite: keine fremden Adressen, keine neuen Fenster.
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                }
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += (_, _) => Status.Visibility = Visibility.Collapsed;
            // Nachrichten der Seite (KI-Liste, Bot bauen lassen). Antworten gehen auf dem UI-Thread zurück.
            core.WebMessageReceived += async (_, e) =>
            {
                if (JsonNode.Parse(e.WebMessageAsJson) is not JsonObject message)
                {
                    return;
                }

                // Die Seite will die Tastatur (selbst steuern): Fokus von KI-Nexus in die Arena holen.
                if ((string?)message["typ"] == "fokus")
                {
                    Web.Focus();
                    return;
                }

                await vm.HandleAsync(message, reply => Dispatcher.BeginInvoke(() => Post(core, reply)));
            };
            Web.Source = new Uri($"https://{Host}/index.html?akzent={Uri.EscapeDataString(AccentHex())}");
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException
                                       or System.Runtime.InteropServices.COMException)
        {
            Status.Text = $"Die Arena konnte nicht starten: {ex.Message}";
        }
    }

    /// <summary>
    /// Antwort an die Seite. Kommt sie erst, wenn die Arena schon zu ist (z.B. eine KI-Taktik beim Schliessen der App), wird sie verworfen.
    /// </summary>
    private static void Post(CoreWebView2 core, System.Text.Json.Nodes.JsonObject reply)
    {
        try
        {
            core.PostWebMessageAsJson(reply.ToJsonString());
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // Seite oder WebView2 schon geschlossen: niemand wartet mehr auf die Antwort.
        }
    }

    /// <summary>Akzentfarbe aus dem Theme, damit die Knöpfe der Seite zur App passen.</summary>
    private static string AccentHex() =>
        Application.Current.TryFindResource("Brush.Accent") is SolidColorBrush brush
            ? $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}"
            : "#A78BFA";
}
