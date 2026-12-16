using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KiNexus.Core.Inference;
using KiNexus.Core.Mods;
using Microsoft.Win32;
using Serilog;

namespace KiNexus.App.ViewModels;

/// <summary>
/// Ein Reiter aus einer Erweiterung (Elios-Format 1, Art "tab"). Die Seite der Erweiterung läuft in WebView2 (Ansicht: ModTabView).
/// Hier werden ihre Nachrichten beantwortet. Sie sieht nur ihren eigenen Ordner; KI und Dateien nur mit dem Recht in mod.json.
/// </summary>
public sealed class ModTabViewModel(ModInfo mod, string profileFolder, EngineManager engines, IChatShell shell)
    : TabViewModel("mod:" + mod.Id, mod.Name, Glyphs.Tool)
{
    private const long MaxFileBytes = 5 * 1024 * 1024;
    private ImageSource? _iconImage;
    private bool _iconLoaded;

    public ModInfo Mod { get; } = mod;

    /// <summary>Gemeinsames WebView2-Profil aller Erweiterungen (jede hat ihre eigene Adresse, also eigenen Speicher).</summary>
    public string ProfileFolder { get; } = profileFolder;

    /// <summary>Adresse der Erweiterung in WebView2, z.B. notizen.mod.kinexus.</summary>
    public string Host => $"{Mod.Id}.mod.kinexus";

    public override ImageSource? IconImage
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconLoaded = true;
                _iconImage = LoadIcon(Mod.IconPath);
            }

            return _iconImage;
        }
    }

    private static BitmapImage? LoadIcon(string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 32;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException)
        {
            Log.Warning(ex, "Symbol der Erweiterung {Path} nicht lesbar.", path);
            return null;
        }
    }

    /// <summary>
    /// Eine Anfrage der Seite: { typ, nr, … }. Die Antwort ist immer { typ: "antwort", nr, ok, wert | fehler }.
    /// </summary>
    public async Task HandleAsync(JsonObject message, Action<JsonObject> post)
    {
        var number = message["nr"]?.DeepClone();
        try
        {
            var value = await AnswerAsync((string?)message["typ"] ?? "", message);
            post(new JsonObject { ["typ"] = "antwort", ["nr"] = number, ["ok"] = true, ["wert"] = value });
        }
        catch (Exception ex) when (ex is ModRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException
                                       or FormatException)
        {
            post(new JsonObject { ["typ"] = "antwort", ["nr"] = number, ["ok"] = false, ["fehler"] = ex.Message });
        }
    }

    private async Task<JsonNode?> AnswerAsync(string type, JsonObject message)
    {
        switch (type)
        {
            case "info":
                return new JsonObject
                {
                    ["id"] = Mod.Id,
                    ["name"] = Mod.Name,
                    ["version"] = Mod.Version,
                    ["kiNexus"] = AppInfo.Version,
                    ["rechte"] = new JsonArray([.. Mod.Permissions.Select(p => (JsonNode?)p)]),
                };
            case "einstellungen":
                return ModLoader.ReadSettings(Mod);
            case "lesen":
            {
                var path = OwnFile(message);
                if (!File.Exists(path))
                {
                    return null;
                }

                CheckSize(new FileInfo(path).Length);
                return await File.ReadAllTextAsync(path);
            }
            case "schreiben":
            {
                var path = OwnFile(message);
                if (string.Equals(Path.GetFileName(path), ModLoader.ManifestFile, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ModRequestException("mod.json darf die Erweiterung nicht ändern.");
                }

                var text = (string?)message["text"] ?? "";
                CheckSize(Encoding.UTF8.GetByteCount(text));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, text);
                return true;
            }
            case "ki":
                Require("ki");
                return await AskKiAsync((string?)message["text"] ?? "", (string?)message["system"]);
            case "dateiOeffnen":
                Require("dateien");
                return OpenFile();
            case "dateiSpeichern":
                Require("dateien");
                return SaveFile((string?)message["name"] ?? "datei.txt", (string?)message["text"] ?? "");
            default:
                throw new ModRequestException($"Unbekannte Anfrage \"{type}\".");
        }
    }

    private void Require(string permission)
    {
        if (!Mod.Allows(permission))
        {
            throw new ModRequestException($"Recht \"{permission}\" fehlt in mod.json.");
        }
    }

    private string OwnFile(JsonObject message) =>
        ModLoader.ResolveInside(Mod.Folder, (string?)message["datei"] ?? "")
        ?? throw new ModRequestException("Nur Dateien im eigenen Ordner der Erweiterung.");

    private static void CheckSize(long bytes)
    {
        if (bytes > MaxFileBytes)
        {
            throw new ModRequestException("Datei grösser als 5 MB.");
        }
    }

    /// <summary>Fragt die KI, die oben in der Kopfleiste gewählt ist. Gibt die ganze Antwort zurück.</summary>
    private async Task<string> AskKiAsync(string text, string? system)
    {
        if (shell.SelectedKi is not { } ki)
        {
            throw new ModRequestException("Keine KI gewählt.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ModRequestException("Kein Text für die KI.");
        }

        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(system))
        {
            messages.Add(new ChatMessage(ChatRole.System, system));
        }

        messages.Add(new ChatMessage(ChatRole.User, text));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var answer = new StringBuilder();
        await foreach (var chunk in engines.StreamAsync(new ChatRequest(ki, messages, Think: false), null, timeout.Token))
        {
            answer.Append(chunk.Text);
        }

        return answer.ToString();
    }

    private static JsonObject? OpenFile()
    {
        var dialog = new OpenFileDialog { Title = "Datei für die Erweiterung öffnen" };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        CheckSize(new FileInfo(dialog.FileName).Length);
        return new JsonObject { ["name"] = Path.GetFileName(dialog.FileName), ["text"] = File.ReadAllText(dialog.FileName) };
    }

    private static bool SaveFile(string name, string text)
    {
        var dialog = new SaveFileDialog { Title = "Datei der Erweiterung speichern", FileName = Path.GetFileName(name) };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        File.WriteAllText(dialog.FileName, text);
        return true;
    }
}

/// <summary>Eine Anfrage der Erweiterung, die nicht erlaubt oder ungültig ist. Die Meldung geht an die Seite zurück.</summary>
public sealed class ModRequestException(string message) : Exception(message);
