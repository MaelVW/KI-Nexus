using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KiNexus.Core.Tools;

namespace KiNexus.App.Desktop;

/// <summary>
/// Echte Steuerung des PCs für das Tool „PC steuern“: Fenster über Win32, Elemente über UI Automation,
/// Maus und Tastatur über SendInput. Die App ist PerMonitorV2: alle Koordinaten sind echte Bildschirmpixel.
/// Esc (vom Benutzer gedrückt) stoppt: danach wirft jede Aktion.
/// </summary>
public sealed class DesktopSession : IDesktopSession, IDisposable
{
    private const int MaxVisited = 2500;
    private const int MaxElements = 80;
    private const int MaxScreenshotWidth = 1280;

    private static readonly ControlType[] Interactive =
    [
        ControlType.Button, ControlType.Edit, ControlType.Hyperlink, ControlType.MenuItem, ControlType.ListItem, ControlType.TabItem,
        ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox, ControlType.TreeItem, ControlType.SplitButton, ControlType.DataItem,
        ControlType.Document,
    ];

    private readonly int _ownProcess = Environment.ProcessId;
    private readonly Lock _gate = new();
    private System.Threading.Timer? _escWatch;
    private volatile bool _stopped;
    private long _ignoreEscUntil;
    private List<IntPtr> _windows = [];
    private List<Rect> _elementRects = [];
    private IntPtr _lastWindow;
    private (int Left, int Top, double Scale) _shot = (0, 0, 1);

    public string CurrentWindow => Title(_lastWindow != IntPtr.Zero ? _lastWindow : GetForegroundWindow());

    public void Begin()
    {
        _stopped = false;
        _escWatch?.Dispose();
        _escWatch = new System.Threading.Timer(_ =>
        {
            if ((GetAsyncKeyState(0x1B) & 0x8000) != 0 && Environment.TickCount64 > Interlocked.Read(ref _ignoreEscUntil))
            {
                _stopped = true;
            }
        }, null, 0, 50);
    }

    public void End()
    {
        _escWatch?.Dispose();
        _escWatch = null;
    }

    public void Dispose() => End();

    private void Check()
    {
        if (_stopped)
        {
            throw new OperationCanceledException("Mit Esc gestoppt.");
        }
    }

    // ----------------------------------------------------------------- Fenster

    public IReadOnlyList<DesktopWindow> Windows()
    {
        var found = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (IsCandidate(hwnd))
            {
                found.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);
        lock (_gate)
        {
            _windows = found;
        }

        return [.. found.Select((h, i) => new DesktopWindow(i + 1, Title(h), ProcessName(h)))];
    }

    private bool IsCandidate(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4) != IntPtr.Zero || (GetWindowLong(hwnd, -20) & 0x80) != 0 || Title(hwnd).Length == 0)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _ownProcess)
        {
            return false;
        }

        return DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    public async Task<string> FocusAsync(int window, CancellationToken ct)
    {
        Check();
        IntPtr hwnd;
        lock (_gate)
        {
            hwnd = window >= 1 && window <= _windows.Count ? _windows[window - 1] : IntPtr.Zero;
        }

        if (hwnd == IntPtr.Zero)
        {
            return $"Ein Fenster {window} gibt es nicht. Ruf fenster() auf.";
        }

        BringToFront(hwnd);
        await Task.Delay(300, ct).ConfigureAwait(false);
        return $"Vorne ist jetzt: {Title(GetForegroundWindow())}";
    }

    private void BringToFront(IntPtr hwnd)
    {
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, 9);
        }

        // Windows lässt nur nach einer Eingabe das Fenster wechseln: kurz Alt drücken (ändert sonst nichts).
        SendKeys([(0x12, false), (0x12, true)]);
        SetForegroundWindow(hwnd);
        _lastWindow = hwnd;
    }

    public async Task<string> StartAsync(string program, CancellationToken ct)
    {
        Check();
        var before = GetForegroundWindow();
        try
        {
            Process.Start(new ProcessStartInfo(program.Trim().Trim('"')) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            // Nicht direkt startbar (z.B. „Spotify“ aus dem Startmenü): über die Windows-Suche.
            SendKeys([(0x5B, false), (0x5B, true)]);
            await Task.Delay(700, ct).ConfigureAwait(false);
            TypeText(program);
            await Task.Delay(900, ct).ConfigureAwait(false);
            SendKeys([(0x0D, false), (0x0D, true)]);
        }

        for (var i = 0; i < 20 && GetForegroundWindow() == before; i++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        await Task.Delay(500, ct).ConfigureAwait(false);
        _lastWindow = GetForegroundWindow();
        return $"Gestartet: {program}. Vorne ist jetzt: {Title(_lastWindow)}";
    }

    // ----------------------------------------------------------------- Lesen

    public Task<DesktopView> ReadAsync(CancellationToken ct)
    {
        Check();
        var hwnd = GetForegroundWindow();
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _ownProcess)
        {
            if (_lastWindow == IntPtr.Zero || !IsWindow(_lastWindow))
            {
                return Task.FromResult(new DesktopView("KI-Nexus", "KI-Nexus", "Vorne ist KI-Nexus selbst. Hol mit fenster() und aktivieren() ein anderes Fenster nach vorne.", []));
            }

            hwnd = _lastWindow;
        }

        _lastWindow = hwnd;
        return Task.Run(() => Read(hwnd), ct);
    }

    private DesktopView Read(IntPtr hwnd)
    {
        var root = AutomationElement.FromHandle(hwnd);
        var elements = new List<DesktopElement>();
        var rects = new List<Rect>();
        var text = new StringBuilder();
        var queue = new Queue<AutomationElement>();
        queue.Enqueue(root);
        var walker = TreeWalker.ControlViewWalker;
        var visited = 0;
        while (queue.Count > 0 && visited < MaxVisited && elements.Count < MaxElements)
        {
            var element = queue.Dequeue();
            visited++;
            try
            {
                var info = element.Current;
                if (!info.IsOffscreen && element != root)
                {
                    if (info.ControlType == ControlType.Text && info.Name.Length > 0 && text.Length < DesktopTool.MaxTextChars)
                    {
                        text.Append(info.Name).Append('\n');
                    }
                    else if (Interactive.Contains(info.ControlType) && info.IsEnabled && !info.BoundingRectangle.IsEmpty)
                    {
                        var value = info.IsPassword ? "" : ValueOf(element, info.ControlType);
                        if (info.ControlType == ControlType.Document && value.Length > 0 && text.Length < DesktopTool.MaxTextChars)
                        {
                            text.Append(value).Append('\n');
                        }

                        var label = info.Name.Length > 0 ? info.Name : info.HelpText.Length > 0 ? info.HelpText : info.AutomationId;
                        elements.Add(new DesktopElement(elements.Count + 1, info.ControlType.ProgrammaticName.Replace("ControlType.", "", StringComparison.Ordinal).ToLowerInvariant(),
                            label, info.ControlType == ControlType.Document ? "" : value, info.IsPassword));
                        rects.Add(info.BoundingRectangle);
                    }
                }

                for (var child = walker.GetFirstChild(element); child is not null; child = walker.GetNextSibling(child))
                {
                    queue.Enqueue(child);
                }
            }
            catch (ElementNotAvailableException)
            {
                // Element ist während des Lesens verschwunden.
            }
        }

        lock (_gate)
        {
            _elementRects = rects;
        }

        return new DesktopView(Title(hwnd), ProcessName(hwnd), text.ToString().Trim(), elements);
    }

    private static string ValueOf(AutomationElement element, ControlType type)
    {
        try
        {
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
            {
                return ((ValuePattern)value).Current.Value ?? "";
            }

            if (type == ControlType.Document && element.TryGetCurrentPattern(TextPattern.Pattern, out var textPattern))
            {
                return ((TextPattern)textPattern).DocumentRange.GetText(DesktopTool.MaxTextChars);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ElementNotAvailableException)
        {
        }

        return "";
    }

    // ----------------------------------------------------------------- Maus und Tastatur

    public async Task<string> ClickAsync(int element, ClickKind kind, CancellationToken ct)
    {
        Check();
        Rect rect;
        lock (_gate)
        {
            if (element < 1 || element > _elementRects.Count)
            {
                return $"Ein Element {element} gibt es nicht. Lies das Fenster neu.";
            }

            rect = _elementRects[element - 1];
        }

        return await ClickPointAsync((int)(rect.Left + rect.Width / 2), (int)(rect.Top + rect.Height / 2), kind, ct).ConfigureAwait(false);
    }

    public Task<string> ClickAtAsync(int x, int y, ClickKind kind, CancellationToken ct)
    {
        Check();
        var (left, top, scale) = _shot;
        return ClickPointAsync(left + (int)(x / scale), top + (int)(y / scale), kind, ct);
    }

    private async Task<string> ClickPointAsync(int x, int y, ClickKind kind, CancellationToken ct)
    {
        if (_lastWindow != IntPtr.Zero && GetForegroundWindow() != _lastWindow && IsWindow(_lastWindow))
        {
            BringToFront(_lastWindow);
            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        SetCursorPos(x, y);
        var (down, up) = kind == ClickKind.Right ? (0x0008u, 0x0010u) : (0x0002u, 0x0004u);
        var clicks = kind == ClickKind.Double ? 2 : 1;
        for (var i = 0; i < clicks; i++)
        {
            SendMouse(down, 0);
            SendMouse(up, 0);
        }

        await Task.Delay(400, ct).ConfigureAwait(false);
        _lastWindow = OwnOr(GetForegroundWindow());
        return $"Geklickt bei {x}, {y}. Vorne ist: {Title(_lastWindow)}. Lies das Fenster neu, um das Ergebnis zu sehen.";
    }

    public async Task<string> TypeAsync(int? element, string text, CancellationToken ct)
    {
        Check();
        if (element is { } number)
        {
            var clicked = await ClickAsync(number, ClickKind.Left, ct).ConfigureAwait(false);
            if (clicked.StartsWith("Ein Element", StringComparison.Ordinal))
            {
                return clicked;
            }
        }
        else if (_lastWindow != IntPtr.Zero && GetForegroundWindow() != _lastWindow && IsWindow(_lastWindow))
        {
            BringToFront(_lastWindow);
            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        TypeText(text);
        await Task.Delay(200, ct).ConfigureAwait(false);
        return $"Getippt ({text.Length} Zeichen).";
    }

    public async Task<string> KeysAsync(string keys, CancellationToken ct)
    {
        Check();
        var codes = new List<ushort>();
        foreach (var part in keys.ToLowerInvariant().Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (KeyCode(part) is not { } code)
            {
                return $"Die Taste „{part}“ kenne ich nicht. Beispiele: enter, tab, esc, ctrl+s, alt+f4, win, f5, up, a.";
            }

            codes.Add(code);
        }

        if (_lastWindow != IntPtr.Zero && GetForegroundWindow() != _lastWindow && IsWindow(_lastWindow))
        {
            BringToFront(_lastWindow);
            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        SendKeys([.. codes.Select(c => (c, false)), .. Enumerable.Reverse(codes).Select(c => (c, true))]);
        await Task.Delay(400, ct).ConfigureAwait(false);
        _lastWindow = OwnOr(GetForegroundWindow());
        return $"Gedrückt: {keys}. Vorne ist: {Title(_lastWindow)}";
    }

    public async Task<string> ScrollAsync(bool down, CancellationToken ct)
    {
        Check();
        var hwnd = _lastWindow != IntPtr.Zero ? _lastWindow : GetForegroundWindow();
        if (GetWindowRect(hwnd, out var r))
        {
            SetCursorPos((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
        }

        SendMouse(0x0800, down ? -360 : 360);
        await Task.Delay(300, ct).ConfigureAwait(false);
        return down ? "Nach unten gescrollt." : "Nach oben gescrollt.";
    }

    /// <summary>Gehört das Fenster zu KI-Nexus, bleibt das letzte fremde Fenster das Ziel.</summary>
    private IntPtr OwnOr(IntPtr hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        return pid == _ownProcess ? _lastWindow : hwnd;
    }

    private void TypeText(string text)
    {
        var inputs = new List<Input>();
        foreach (var c in text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            if (c == '\n' || c == '\t')
            {
                var vk = (ushort)(c == '\n' ? 0x0D : 0x09);
                inputs.Add(Key(vk, 0, 0));
                inputs.Add(Key(vk, 0, 0x0002));
            }
            else
            {
                inputs.Add(Key(0, c, 0x0004));
                inputs.Add(Key(0, c, 0x0004 | 0x0002));
            }
        }

        Send(inputs);
    }

    private void SendKeys(IEnumerable<(ushort Code, bool Up)> keys) =>
        Send([.. keys.Select(k => Key(k.Code, 0, (k.Up ? 0x0002u : 0) | (IsExtended(k.Code) ? 0x0001u : 0)))]);

    private void SendMouse(uint flags, int wheel) =>
        Send([new Input { Type = 0, Union = new InputUnion { Mouse = new MouseInput { Flags = flags, MouseData = wheel } } }]);

    private void Send(List<Input> inputs)
    {
        // Eigene Esc-Tasten sollen die KI nicht stoppen.
        Interlocked.Exchange(ref _ignoreEscUntil, Environment.TickCount64 + 300);
        if (inputs.Count > 0)
        {
            _ = SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<Input>());
        }

        Interlocked.Exchange(ref _ignoreEscUntil, Environment.TickCount64 + 300);
    }

    private static Input Key(ushort vk, ushort scan, uint flags) =>
        new() { Type = 1, Union = new InputUnion { Keyboard = new KeyboardInput { Vk = vk, Scan = scan, Flags = flags } } };

    private static bool IsExtended(ushort vk) => vk is >= 0x21 and <= 0x2E or 0x5B;

    internal static ushort? KeyCode(string name) => name switch
    {
        "enter" or "return" => 0x0D,
        "tab" => 0x09,
        "esc" or "escape" => 0x1B,
        "space" or "leer" => 0x20,
        "backspace" => 0x08,
        "delete" or "del" or "entf" => 0x2E,
        "insert" => 0x2D,
        "home" or "pos1" => 0x24,
        "end" or "ende" => 0x23,
        "pageup" => 0x21,
        "pagedown" => 0x22,
        "up" or "arrowup" => 0x26,
        "down" or "arrowdown" => 0x28,
        "left" or "arrowleft" => 0x25,
        "right" or "arrowright" => 0x27,
        "ctrl" or "strg" or "control" => 0x11,
        "shift" => 0x10,
        "alt" => 0x12,
        "win" or "windows" => 0x5B,
        _ when name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]) => char.ToUpperInvariant(name[0]),
        _ when name.Length is 2 or 3 && name[0] == 'f' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12 => (ushort)(0x6F + f),
        _ => null,
    };

    // ----------------------------------------------------------------- Bildschirmfoto

    public Task<(string Path, int Width, int Height)> ScreenshotAsync(CancellationToken ct)
    {
        Check();
        var hwnd = _lastWindow != IntPtr.Zero ? _lastWindow : GetForegroundWindow();
        var monitor = MonitorFromWindow(hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        var (left, top) = (info.Monitor.Left, info.Monitor.Top);
        var (width, height) = (info.Monitor.Right - left, info.Monitor.Bottom - top);

        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(memory, bitmap);
        BitmapSource image;
        try
        {
            BitBlt(memory, 0, 0, width, height, screen, left, top, 0x00CC0020);
            image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            _ = ReleaseDC(IntPtr.Zero, screen);
        }

        var scale = width > MaxScreenshotWidth ? MaxScreenshotWidth / (double)width : 1;
        if (scale < 1)
        {
            image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        }

        _shot = (left, top, scale);
        var path = Path.Combine(Path.GetTempPath(), "KiNexus", $"pc-{Guid.NewGuid():N}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var file = File.Create(path))
        {
            encoder.Save(file);
        }

        return Task.FromResult((path, image.PixelWidth, image.PixelHeight));
    }

    // ----------------------------------------------------------------- Win32

    private static string Title(IntPtr hwnd)
    {
        var text = new StringBuilder(512);
        _ = GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static string ProcessName(IntPtr hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return "?";
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public int MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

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
}
