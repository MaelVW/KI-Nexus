using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace KiNexus.App.Views;

/// <summary>
/// Schnellfenster (Ideen „Schnellstarter“, „Zwischenablage-KI“, „Bildschirm-Frage“): Strg+Alt+K öffnet überall ein kleines Fenster.
/// Kurze Frage an die KI, oder den kopierten Text übersetzen, kürzen, umformulieren. „Bildschirm“ hängt ein Bildschirmfoto an
/// (nur auf Klick, nur bei KIs, die Bilder verstehen). Nichts wird gespeichert; die Antwort lässt sich kopieren.
/// </summary>
public sealed class QuickWindow : Window
{
    private const int HotkeyId = 0x4B4E; // "KN"
    private const uint ModControl = 0x2, ModAlt = 0x1, ModNoRepeat = 0x4000, KeyK = 0x4B;

    private static QuickWindow? _open;

    private readonly IServiceProvider _services;
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _answer = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 320 };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _screen = new() { Content = "Bildschirm mitschicken", Margin = new Thickness(0, 8, 0, 0), ToolTip = "Macht beim Senden ein Bildschirmfoto (ohne dieses Fenster). Nur bei KIs, die Bilder verstehen." };
    private CancellationTokenSource? _cancel;

    private QuickWindow(IServiceProvider services)
    {
        _services = services;
        Title = "KI-Nexus – Schnellfenster";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        if (Application.Current.TryFindResource("Window.Nexus") is Style style)
        {
            Style = style;
        }

        foreach (var box in new Control[] { _input, _screen })
        {
            box.SetResourceReference(ForegroundProperty, "Brush.Text");
        }

        _answer.SetResourceReference(ForegroundProperty, "Brush.Text");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        AutomationName(_input, "Frage an die KI");

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(MakeButton("Fragen (Enter)", () => AskAsync(_input.Text, null), primary: true));
        actions.Children.Add(MakeButton("Übersetzen", () => ClipboardAsync("Übersetze diesen Text. Ist er Deutsch, auf Englisch, sonst auf Deutsch. Nur die Übersetzung.")));
        actions.Children.Add(MakeButton("Kürzen", () => ClipboardAsync("Kürze diesen Text auf das Wichtigste, gleiche Sprache. Nur der gekürzte Text.")));
        actions.Children.Add(MakeButton("Umformulieren", () => ClipboardAsync("Formuliere diesen Text klarer und freundlicher, gleiche Sprache. Nur der neue Text.")));
        actions.Children.Add(MakeButton("Antwort kopieren", () =>
        {
            if (_answer.Text.Length > 0)
            {
                Clipboard.SetText(_answer.Text);
                _status.Text = "Kopiert.";
            }

            return Task.CompletedTask;
        }));

        var hint = new TextBlock
        {
            Text = "Frage tippen und Enter. Die Knöpfe Übersetzen, Kürzen und Umformulieren nehmen den kopierten Text. Esc schliesst.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
            FontSize = 12,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        var answerBox = new Border { Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(6), Child = _answer };
        answerBox.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
        Content = new StackPanel { Margin = new Thickness(16), Children = { hint, _input, _screen, actions, answerBox, _status } };

        _input.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift)
            {
                e.Handled = true;
                await AskAsync(_input.Text, null);
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
        Closed += (_, _) =>
        {
            _cancel?.Cancel();
            _open = null;
        };
        Loaded += (_, _) => _input.Focus();
    }

    /// <summary>Meldet Strg+Alt+K beim Hauptfenster an. Ist das Kürzel schon belegt, gibt es nur den Eintrag im Menü nicht.</summary>
    public static void RegisterHotkey(Window main, IServiceProvider services)
    {
        var handle = new WindowInteropHelper(main).EnsureHandle();
        if (!RegisterHotKey(handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, KeyK))
        {
            Serilog.Log.Warning("Tastenkürzel Strg+Alt+K ist schon belegt; das Schnellfenster geht nur über die App.");
            return;
        }

        HwndSource.FromHwnd(handle)?.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg == 0x0312 && wParam.ToInt32() == HotkeyId)
            {
                Show(services);
                handled = true;
            }

            return IntPtr.Zero;
        });
        main.Closed += (_, _) => UnregisterHotKey(handle, HotkeyId);
    }

    public static void Show(IServiceProvider services)
    {
        if (_open is null)
        {
            _open = new QuickWindow(services);
            _open.Show();
        }

        _open.Activate();
        _open._input.Focus();
    }

    private Button MakeButton(string text, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 6) };
        if (primary && Application.Current.TryFindResource("Button.Primary") is Style style)
        {
            button.Style = style;
        }

        button.Click += async (_, _) => await action();
        return button;
    }

    private Task ClipboardAsync(string instruction)
    {
        var text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
        if (text.Length == 0)
        {
            _status.Text = "In der Zwischenablage ist kein Text. Zuerst etwas kopieren (Strg+C).";
            return Task.CompletedTask;
        }

        return AskAsync(text.Length > 12_000 ? text[..12_000] : text, instruction);
    }

    private async Task AskAsync(string question, string? instruction)
    {
        question = question.Trim();
        if (question.Length == 0)
        {
            return;
        }

        var settings = _services.GetRequiredService<ISettingsService>().Current;
        var kis = _services.GetRequiredService<IKiRegistry>();
        var engines = _services.GetRequiredService<EngineManager>();
        var ki = engines.LoadedKi ?? kis.Find(settings.DefaultKiId) ?? kis.All.FirstOrDefault();
        if (ki is null)
        {
            _status.Text = "Es gibt noch keine KI. Leg zuerst eine im Create-Hub an.";
            return;
        }

        string? shot = null;
        if (_screen.IsChecked == true && instruction is null)
        {
            if (!ki.SupportsImages)
            {
                _status.Text = $"{ki.DisplayName} versteht keine Bilder. Ohne Bildschirmfoto fragen oder eine Bild-KI wählen.";
                return;
            }

            shot = await CaptureScreenAsync();
        }

        _cancel?.Cancel();
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        var messages = new List<ChatMessage>();
        if (ki.SystemPrompt.Trim().Length > 0)
        {
            messages.Add(new ChatMessage(ChatRole.System, ki.SystemPrompt));
        }

        messages.Add(new ChatMessage(ChatRole.User, instruction is null ? question : $"{instruction}\n\nText:\n{question}", shot is null ? null : [shot]));
        _answer.Text = "";
        _status.Text = engines.LoadedKi?.Id == ki.Id ? $"{ki.DisplayName} antwortet …" : $"{ki.DisplayName} wird geladen …";
        var answer = new StringBuilder();
        try
        {
            await foreach (var chunk in engines.StreamAsync(new ChatRequest(ki, messages, Think: false, MaxTokens: 1500), null, token))
            {
                answer.Append(chunk.Text);
                _answer.Text = answer.ToString().TrimStart();
                _answer.ScrollToEnd();
                _status.Text = $"{ki.DisplayName} antwortet …";
            }

            _status.Text = $"{ki.DisplayName} · fertig";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Http.HttpRequestException)
        {
            _status.Text = $"Ging nicht: {ex.Message}";
        }
        finally
        {
            if (shot is not null)
            {
                try
                {
                    File.Delete(shot);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>Bildschirmfoto des Hauptbildschirms ohne dieses Fenster, als PNG im Temp-Ordner (wird danach gelöscht).</summary>
    private async Task<string> CaptureScreenAsync()
    {
        Opacity = 0;
        await Task.Delay(200);
        try
        {
            var width = GetSystemMetrics(0);
            var height = GetSystemMetrics(1);
            var screen = GetDC(IntPtr.Zero);
            var memory = CreateCompatibleDC(screen);
            var bitmap = CreateCompatibleBitmap(screen, width, height);
            var old = SelectObject(memory, bitmap);
            BitmapSource image;
            try
            {
                BitBlt(memory, 0, 0, width, height, screen, 0, 0, 0x00CC0020);
                image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            finally
            {
                SelectObject(memory, old);
                DeleteObject(bitmap);
                DeleteDC(memory);
                _ = ReleaseDC(IntPtr.Zero, screen);
            }

            var path = Path.Combine(Path.GetTempPath(), "KiNexus", $"bildschirm-{Guid.NewGuid():N}.png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create(path))
            {
                encoder.Save(file);
            }

            return path;
        }
        finally
        {
            Opacity = 1;
        }
    }

    private static void AutomationName(DependencyObject element, string name) => System.Windows.Automation.AutomationProperties.SetName(element, name);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, uint rop);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
