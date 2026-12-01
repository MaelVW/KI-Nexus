using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KiNexus.Core.Tools;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace KiNexus.App.Browser;

/// <summary>
/// Der KI-Browser (Tool Browser): ein eigenes Fenster mit WebView2 (Edge), das der Benutzer mitsieht und jederzeit stoppen oder übernehmen kann.
/// Profil (Cookies, Anmeldungen) in data\browser, getrennt vom eigenen Browser. Alle Aufrufe laufen im UI-Thread.
/// Klicks und Tasten gehen über das DevTools-Protokoll (echte Maus- und Tastatur-Ereignisse, auch für Spiele).
/// </summary>
public sealed class BrowserSession(string dataDirectory, ILogger<BrowserSession> logger) : IBrowserSession
{
    private static readonly TimeSpan NavigationTimeout = TimeSpan.FromSeconds(30);

    private Window? _window;
    private WebView2? _web;
    private TextBox? _address;
    private TextBlock? _banner;
    private Border? _bannerBox;
    private Button? _stopButton;
    private volatile bool _stopped;
    private int _navigations;
    private TaskCompletionSource<bool>? _navigation;
    private (int Width, int Height) _lastShot;
    private int _shotNumber;

    // ------------------------------------------------------------------ IBrowserSession

    /// <summary>Titel und Adresse der offenen Seite (wird bei jeder Navigation nachgeführt). Null = kein Fenster oder leere Seite.</summary>
    public string? CurrentPage { get; private set; }

    public void Begin(string task)
    {
        _stopped = false;
        _ = OnUi(async () =>
        {
            await EnsureWindowAsync();
            SetBanner("KI arbeitet: " + task, mine: false);
            if (_stopButton is not null)
            {
                _stopButton.IsEnabled = true;
            }

            return true;
        });
    }

    public void ShowStatus(string text) => _ = OnUi(() =>
    {
        SetBanner(text, mine: false);
        return Task.FromResult(true);
    });

    public Task<BrowserPage> OpenAsync(string url, CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("Nur vollständige Adressen mit http:// oder https:// gehen.");
        }

        await KiNexus.Engines.Tools.WebPageReader.EnsurePublicAsync(uri, ct);
        await EnsureWindowAsync();
        var navigation = StartWaitingForNavigation();
        _web!.CoreWebView2.Navigate(uri.ToString());
        await WaitAsync(navigation, ct);
        await Task.Delay(800, ct);
        return await ReadCoreAsync();
    });

    public Task<BrowserPage> ReadAsync(CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        await EnsureWindowAsync();
        return await ReadCoreAsync();
    });

    public Task<string> ClickAsync(int element, CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        var center = await ScriptAsync(BrowserScripts.Center(element));
        if (center is null or "null")
        {
            return $"Element {element} gibt es nicht (mehr). Lies die Seite neu.";
        }

        using var point = JsonDocument.Parse(center);
        var x = point.RootElement.GetProperty("x").GetDouble();
        var y = point.RootElement.GetProperty("y").GetDouble();
        return await MouseClickAsync(x, y, ct);
    });

    public Task<string> ClickAtAsync(int x, int y, CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        if (_lastShot.Width == 0)
        {
            return "Zuerst ansehen() für ein Bildschirmfoto.";
        }

        using var viewport = JsonDocument.Parse(await ScriptAsync(BrowserScripts.Viewport) ?? "{}");
        var width = viewport.RootElement.TryGetProperty("w", out var w) ? w.GetDouble() : _lastShot.Width;
        var height = viewport.RootElement.TryGetProperty("h", out var h) ? h.GetDouble() : _lastShot.Height;
        return await MouseClickAsync(x * width / _lastShot.Width, y * height / _lastShot.Height, ct);
    });

    public Task<string> TypeAsync(int element, string text, bool submit, CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        var tag = await ScriptAsync(BrowserScripts.Focus(element));
        if (tag is null or "missing")
        {
            return $"Feld {element} gibt es nicht (mehr). Lies die Seite neu.";
        }

        if (tag == "select")
        {
            return await ScriptAsync(BrowserScripts.SelectOption(element, text)) ?? "";
        }

        await CdpAsync("Input.insertText", new JsonObject { ["text"] = text });
        if (submit)
        {
            var navigation = StartWaitingForNavigation();
            await KeyCoreAsync("Enter");
            await SettleAsync(navigation, ct);
        }

        return $"Getippt{(submit ? " und Enter gedrückt" : "")}. Jetzt: {_web!.CoreWebView2.DocumentTitle} ({_web.CoreWebView2.Source})";
    });

    public Task<string> KeyAsync(string key, CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        var navigation = StartWaitingForNavigation();
        var result = await KeyCoreAsync(key);
        await SettleAsync(navigation, ct);
        return result;
    });

    public Task<string> ScrollAsync(bool down, CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        await ScriptAsync(BrowserScripts.Scroll(down));
        await Task.Delay(400, ct);
        return down ? "Nach unten gescrollt. Mit lesen() siehst du, was jetzt sichtbar ist." : "Nach oben gescrollt.";
    });

    public Task<(string Path, int Width, int Height)> ScreenshotAsync(CancellationToken ct) => OnUi(async () =>
    {
        ThrowIfStopped();
        await EnsureWindowAsync();
        var folder = Path.Combine(dataDirectory, "fotos");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"foto-{++_shotNumber % 5}.png");
        using (var stream = new MemoryStream())
        {
            await _web!.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            await File.WriteAllBytesAsync(file, stream.ToArray(), ct);
        }

        _lastShot = PngSize(file);
        return (file, _lastShot.Width, _lastShot.Height);
    });

    public Task HandOverAsync(string reason, CancellationToken ct) => OnUi(async () =>
    {
        await EnsureWindowAsync();
        SetBanner("Du bist dran: " + reason, mine: true);
        if (_stopButton is not null)
        {
            _stopButton.IsEnabled = false;
        }

        _window!.Activate();
        _window.Topmost = true;
        _window.Topmost = false;
        return true;
    });

    // ------------------------------------------------------------------ Fenster

    private async Task EnsureWindowAsync()
    {
        if (_window is not null && _web?.CoreWebView2 is not null)
        {
            if (!_window.IsVisible)
            {
                _window.Show();
            }

            return;
        }

        _web = new WebView2();
        _address = new TextBox { Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Adresse (Enter öffnet sie)" };
        _address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Uri.TryCreate(_address.Text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                _web.CoreWebView2?.Navigate(uri.ToString());
            }
        };
        _stopButton = new Button { Content = "KI stoppen", Padding = new Thickness(12, 4, 12, 4), ToolTip = "Die KI macht im Browser nichts mehr. Du kannst selbst weitermachen." };
        _stopButton.Click += (_, _) =>
        {
            _stopped = true;
            SetBanner("Gestoppt. Du hast das Fenster, die KI macht hier nichts mehr.", mine: true);
            _stopButton.IsEnabled = false;
        };
        _banner = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _bannerBox = new Border { Padding = new Thickness(12, 8, 12, 8), Child = _banner };

        var top = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        DockPanel.SetDock(_stopButton, Dock.Right);
        top.Children.Add(_stopButton);
        top.Children.Add(_address);

        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_bannerBox, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(_bannerBox);
        layout.Children.Add(_web);

        _window = new Window
        {
            Title = "KI-Browser (KI-Nexus)",
            Width = 1200,
            Height = 860,
            Content = layout,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        if (Application.Current.TryFindResource("Window.Nexus") is Style style)
        {
            _window.Style = style;
        }

        _window.Closed += (_, _) =>
        {
            _web?.Dispose();
            _web = null;
            _window = null;
            CurrentPage = null;
            _stopped = true; // Fenster zu = KI stoppen.
        };
        _window.Show();

        Directory.CreateDirectory(dataDirectory);
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(dataDirectory, "profil"));
        await _web.EnsureCoreWebView2Async(environment);
        var core = _web.CoreWebView2;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.NavigationStarting += (_, e) =>
        {
            _navigations++;
            // Kein Zugriff aufs eigene Netz (llama-server, Router …), auch nicht über Links oder Weiterleitungen.
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && IsLocal(uri))
            {
                e.Cancel = true;
                SetBanner("Adressen im eigenen Netz sind im KI-Browser gesperrt.", mine: false);
            }
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (_address is not null)
            {
                _address.Text = core.Source;
            }

            UpdateCurrentPage(core);
            _navigation?.TrySetResult(e.IsSuccess);
        };
        core.SourceChanged += (_, _) =>
        {
            if (_address is not null)
            {
                _address.Text = core.Source;
            }
        };
        core.DocumentTitleChanged += (_, _) => UpdateCurrentPage(core);
        // Neue Fenster (target=_blank) im selben Fenster öffnen, damit die KI sie sieht.
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            core.Navigate(e.Uri);
        };
        logger.LogInformation("KI-Browser geöffnet (Profil {Folder}).", Path.Combine(dataDirectory, "profil"));
    }

    private void UpdateCurrentPage(CoreWebView2 core) =>
        CurrentPage = core.Source is { Length: > 0 } source && source != "about:blank"
            ? $"{(core.DocumentTitle is { Length: > 0 } title ? title : "Seite")} ({source})"
            : null;

    private void SetBanner(string text, bool mine)
    {
        if (_banner is null || _bannerBox is null)
        {
            return;
        }

        _banner.Text = text;
        var accent = Application.Current.TryFindResource(mine ? "Brush.Warning" : "Brush.AccentSoft") as Brush ?? Brushes.LightGray;
        _bannerBox.Background = accent;
        _banner.Foreground = mine ? Brushes.Black : Application.Current.TryFindResource("Brush.Text") as Brush ?? Brushes.Black;
    }

    // ------------------------------------------------------------------ Helfer

    private async Task<BrowserPage> ReadCoreAsync()
    {
        var json = await ScriptAsync(BrowserScripts.Read) ?? "{}";
        return BrowserTool.ParsePage(json);
    }

    /// <summary>Führt JavaScript aus und gibt das Ergebnis als Text zurück (WebView2 liefert JSON).</summary>
    private async Task<string?> ScriptAsync(string script)
    {
        var raw = await _web!.CoreWebView2.ExecuteScriptAsync(script);
        if (raw is null or "null")
        {
            return null;
        }

        return raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) : raw;
    }

    private Task<string> CdpAsync(string method, JsonObject parameters) =>
        _web!.CoreWebView2.CallDevToolsProtocolMethodAsync(method, parameters.ToJsonString());

    private async Task<string> MouseClickAsync(double x, double y, CancellationToken ct)
    {
        var navigation = StartWaitingForNavigation();
        foreach (var type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            await CdpAsync("Input.dispatchMouseEvent", new JsonObject
            {
                ["type"] = type,
                ["x"] = x,
                ["y"] = y,
                ["button"] = type == "mouseMoved" ? "none" : "left",
                ["clickCount"] = type == "mouseMoved" ? 0 : 1,
            });
        }

        await SettleAsync(navigation, ct);
        return $"Geklickt. Jetzt: {_web!.CoreWebView2.DocumentTitle} ({_web.CoreWebView2.Source}). Mit lesen() siehst du die Seite.";
    }

    private static readonly Dictionary<string, (string Key, string Code, int VirtualKey, string? Text)> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Enter"] = ("Enter", "Enter", 13, "\r"),
        ["Tab"] = ("Tab", "Tab", 9, null),
        ["Escape"] = ("Escape", "Escape", 27, null),
        ["Space"] = (" ", "Space", 32, " "),
        ["Backspace"] = ("Backspace", "Backspace", 8, null),
        ["ArrowUp"] = ("ArrowUp", "ArrowUp", 38, null),
        ["ArrowDown"] = ("ArrowDown", "ArrowDown", 40, null),
        ["ArrowLeft"] = ("ArrowLeft", "ArrowLeft", 37, null),
        ["ArrowRight"] = ("ArrowRight", "ArrowRight", 39, null),
    };

    private async Task<string> KeyCoreAsync(string name)
    {
        if (!Keys.TryGetValue(name.Trim(), out var key))
        {
            return $"Die Taste „{name}“ kenne ich nicht. Erlaubt: {string.Join(", ", Keys.Keys)}.";
        }

        var down = new JsonObject { ["type"] = "keyDown", ["key"] = key.Key, ["code"] = key.Code, ["windowsVirtualKeyCode"] = key.VirtualKey };
        if (key.Text is not null)
        {
            down["text"] = key.Text;
        }

        await CdpAsync("Input.dispatchKeyEvent", down);
        await CdpAsync("Input.dispatchKeyEvent", new JsonObject { ["type"] = "keyUp", ["key"] = key.Key, ["code"] = key.Code, ["windowsVirtualKeyCode"] = key.VirtualKey });
        return $"Taste {key.Code} gedrückt.";
    }

    private (int Before, Task<bool> Done) StartWaitingForNavigation()
    {
        _navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return (_navigations, _navigation.Task);
    }

    /// <summary>Kurz warten. Hat der Klick eine neue Seite geöffnet, warten bis sie geladen ist.</summary>
    private async Task SettleAsync((int Before, Task<bool> Done) navigation, CancellationToken ct)
    {
        await Task.Delay(1000, ct);
        if (_navigations != navigation.Before)
        {
            await WaitAsync(navigation, ct);
            await Task.Delay(600, ct);
        }
    }

    private static async Task WaitAsync((int Before, Task<bool> Done) navigation, CancellationToken ct)
    {
        try
        {
            await navigation.Done.WaitAsync(NavigationTimeout, ct);
        }
        catch (TimeoutException)
        {
            // Die Seite lädt noch: weitermachen mit dem, was da ist.
        }
    }

    private void ThrowIfStopped()
    {
        if (_stopped)
        {
            throw new InvalidOperationException("Der Benutzer hat die KI im Browser gestoppt (oder das Fenster geschlossen). Nichts mehr im Browser tun.");
        }
    }

    internal static bool IsLocal(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https"))
        {
            return false;
        }

        return uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && KiNexus.Engines.Tools.WebPageReader.IsPrivate(address));
    }

    private static (int Width, int Height) PngSize(string file)
    {
        var header = new byte[24];
        using var stream = File.OpenRead(file);
        stream.ReadExactly(header);
        return ((header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19], (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23]);
    }

    private static Task<T> OnUi<T>(Func<Task<T>> action)
    {
        var dispatcher = Application.Current?.Dispatcher ?? throw new InvalidOperationException("Die App läuft nicht.");
        return dispatcher.CheckAccess() ? action() : dispatcher.InvokeAsync(action).Task.Unwrap();
    }
}
