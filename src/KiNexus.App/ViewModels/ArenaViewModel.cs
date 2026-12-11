using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using KiNexus.Core.Arena;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Paths;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>
/// Tab Arena (Bauplan A0/A1): Roboterkampf in 3D. Die Seite (three.js + Rapier) liegt neben der App in Arena\web,
/// die Ansicht zeigt sie in WebView2. Der Kampf läuft ganz in der Seite und ist deterministisch.
/// Hier: Nachrichten der Seite beantworten (KI-Liste, Bot bauen lassen).
/// </summary>
public sealed class ArenaViewModel(AppPaths paths, EngineManager engines, IKiRegistry kis, KiNexus.Core.Settings.ISettingsService settings, ILogger<ArenaViewModel> logger)
    : TabViewModel("arena", "Arena", Glyphs.Game)
{
    private CancellationTokenSource? _build;
    private readonly SemaphoreSlim _thinking = new(1, 1);
    private readonly ArenaNetwork _network = new();
    private Action<JsonObject>? _post;
    private CancellationTokenSource? _roomLoop;
    private static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Ordner mit index.html, Bibliotheken und Modellen (wird beim Bauen neben die App kopiert).</summary>
    public string WebFolder { get; } = Path.Combine(AppContext.BaseDirectory, "Arena", "web");

    /// <summary>Eigenes WebView2-Profil der Arena (getrennt vom KI-Browser).</summary>
    public string ProfileFolder { get; } = Path.Combine(paths.DataDirectory, "arena", "webview");

    private KiProfile ArenaModel => ArenaBotBuilder.ArenaModel();

    private bool ArenaModelAvailable => File.Exists(paths.Resolve(ArenaModel.BaseModel.Path!));

    /// <summary>Eine Nachricht der Seite. <paramref name="post"/> schickt eine Antwort zurück (als JSON).</summary>
    public async Task HandleAsync(JsonObject message, Action<JsonObject> post)
    {
        switch ((string?)message["typ"])
        {
            case "hallo":
                BindNetwork(post);
                post(new JsonObject
                {
                    ["typ"] = "kis",
                    ["kis"] = new JsonArray([.. kis.All.Select(k => (JsonNode?)new JsonObject { ["id"] = k.Id, ["name"] = k.DisplayName })]),
                    ["arenaModell"] = new JsonObject { ["name"] = ArenaModel.DisplayName, ["verfuegbar"] = ArenaModelAvailable },
                });
                break;
            case "abbrechen":
                _build?.Cancel();
                break;
            case "bauen":
                await BuildAsync(message, post);
                break;
            case "taktik":
                await TacticAsync(message, post);
                break;
            case "netzHost":
                Network(post, () =>
                {
                    _network.Host((string?)message["name"] is { Length: > 0 } name ? name : Environment.UserName);
                    return new JsonObject { ["typ"] = "netzStatus", ["rolle"] = "host", ["port"] = _network.HostPort };
                });
                break;
            case "netzSuchen":
                Network(post, () =>
                {
                    _network.Stop();
                    _network.Discover();
                    StartRoomLoop(post);
                    return new JsonObject { ["typ"] = "netzStatus", ["rolle"] = "suchen" };
                });
                break;
            case "netzBeitreten":
                try
                {
                    _roomLoop?.Cancel();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await _network.JoinAsync((string?)message["adresse"] ?? "", (int?)message["port"] ?? ArenaNetwork.GamePort, timeout.Token);
                    post(new JsonObject { ["typ"] = "netzStatus", ["rolle"] = "spieler" });
                }
                catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException or ArgumentException)
                {
                    post(new JsonObject { ["typ"] = "netzStatus", ["rolle"] = null, ["fehler"] = $"Beitreten ging nicht: {ex.Message}" });
                }

                break;
            case "netzSenden":
                if (message["nachricht"] is JsonObject payload)
                {
                    Network(post, () =>
                    {
                        _network.Send((string?)message["an"] ?? "alle", (JsonObject)payload.DeepClone());
                        return null;
                    });
                }

                break;
            case "netzInternetHost":
            case "netzInternetBeitreten":
                try
                {
                    _roomLoop?.Cancel();
                    var hosting = (string?)message["typ"] == "netzInternetHost";
                    var code = hosting ? ArenaNetwork.NewCode() : ((string?)message["code"] ?? "").Trim().ToUpperInvariant();
                    var server = await _network.RelayAsync(settings.Current.Arena.RelayServers, code, hosting, CancellationToken.None);
                    post(new JsonObject { ["typ"] = "netzStatus", ["rolle"] = hosting ? "host" : "spieler", ["code"] = code, ["server"] = server });
                }
                catch (InvalidOperationException ex)
                {
                    post(new JsonObject { ["typ"] = "netzStatus", ["rolle"] = null, ["fehler"] = ex.Message });
                }

                break;
            case "replaySpeichern":
                post(SaveReplay(message));
                break;
            case "replayListe":
                post(ListReplays());
                break;
            case "replayLaden":
                post(LoadReplay(Path.Combine(ReplayFolder, Path.GetFileName((string?)message["datei"] ?? ""))));
                break;
            case "replayImport":
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Arena-Replay öffnen", Filter = "Arena-Replay (*.json)|*.json" };
                if (dialog.ShowDialog() == true)
                {
                    var target = Path.Combine(ReplayFolder, Path.GetFileName(dialog.FileName));
                    Directory.CreateDirectory(ReplayFolder);
                    if (!string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(dialog.FileName, target, overwrite: true);
                    }

                    post(LoadReplay(target));
                }

                break;
            case "replayOrdner":
                Directory.CreateDirectory(ReplayFolder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", ReplayFolder) { UseShellExecute = true })?.Dispose();
                break;
            case "server":
                await ServerRequestAsync(message, post);
                break;
            case "netzEnde":
                _roomLoop?.Cancel();
                _network.Stop();
                post(new JsonObject { ["typ"] = "netzStatus", ["rolle"] = null });
                break;
        }
    }

    private async Task BuildAsync(JsonObject message, Action<JsonObject> post)
    {
        var slot = (int?)message["slot"] ?? 0;
        var mode = (string?)message["modus"] == "frei" ? "frei" : "gleich";
        var kiId = (string?)message["ki"];
        var ki = kiId == "arena" || mode == "gleich" ? ArenaModel : kis.Find(kiId);
        if (ki is null || (ki.Id == ArenaModel.Id && !ArenaModelAvailable))
        {
            post(Error(slot, ki is null ? "Diese KI gibt es nicht." : $"Das Arena-Modell fehlt: {ArenaModel.BaseModel.Path}"));
            return;
        }

        _build?.Dispose();
        _build = new CancellationTokenSource();
        var token = _build.Token;
        try
        {
            var catalog = ArenaCatalog.Load(Path.Combine(WebFolder, "katalog.json"));
            var started = DateTime.UtcNow;
            var time = ArenaBotBuilder.DefaultTime;
            var progress = new Progress<string>(text => post(new JsonObject
            {
                ["typ"] = "fortschritt", ["slot"] = slot, ["text"] = text,
                ["rest"] = Math.Max(0, (int)(time - (DateTime.UtcNow - started)).TotalSeconds),
            }));
            var builder = new ArenaBotBuilder((request, ct) => engines.StreamAsync(request, new Progress<string>(text => ((IProgress<string>)progress).Report(text)), ct));
            var result = await Task.Run(() => builder.BuildAsync(ki, catalog, mode, (string?)message["wunsch"] ?? "", message["gegner"] as JsonObject,
                progress, time, token), token);
            if (result.Plan is null)
            {
                post(Error(slot, $"Kein gültiger Bot in {time.TotalMinutes:0} Minuten ({result.Attempts} Versuche). Die Vorlage kämpft."));
                return;
            }

            post(new JsonObject
            {
                ["typ"] = "bot", ["slot"] = slot, ["bauplan"] = result.Plan, ["punkte"] = result.Check!.Points, ["masse"] = result.Check.Mass,
                ["versuche"] = result.Attempts, ["sekunden"] = (int)result.Seconds,
                ["korrigiert"] = result.Repaired is { Count: > 0 } changes ? string.Join(", ", changes) : null,
            });
        }
        catch (OperationCanceledException)
        {
            post(Error(slot, "Abgebrochen."));
        }
        catch (Exception ex) when (ex is InferenceException or IOException or JsonException or InvalidDataException)
        {
            logger.LogError(ex, "Arena: Bot bauen fehlgeschlagen.");
            post(Error(slot, ex.Message));
        }
    }

    /// <summary>Replays (A6): JSON-Dateien in data\arena\replays. Zum Teilen die Datei schicken, der andere importiert sie.</summary>
    public string ReplayFolder { get; } = Path.Combine(paths.DataDirectory, "arena", "replays");

    private const int MaxReplayBytes = 2 * 1024 * 1024;

    private JsonObject SaveReplay(JsonObject message)
    {
        if (message["daten"] is not JsonObject data)
        {
            return new JsonObject { ["typ"] = "replay", ["fehler"] = "Keine Daten." };
        }

        var text = data.ToJsonString();
        if (text.Length > MaxReplayBytes)
        {
            return new JsonObject { ["typ"] = "replay", ["fehler"] = "Replay zu gross." };
        }

        var title = new string(((string?)message["name"] ?? "Kampf").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray()).Trim('-');
        var file = $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{(title.Length > 60 ? title[..60] : title)}.json";
        Directory.CreateDirectory(ReplayFolder);
        File.WriteAllText(Path.Combine(ReplayFolder, file), text);
        return new JsonObject { ["typ"] = "replay", ["gespeichert"] = file };
    }

    private JsonObject ListReplays()
    {
        var files = Directory.Exists(ReplayFolder)
            ? new DirectoryInfo(ReplayFolder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(50)
            : [];
        return new JsonObject
        {
            ["typ"] = "replayListe",
            ["liste"] = new JsonArray([.. files.Select(f => (JsonNode?)new JsonObject { ["datei"] = f.Name, ["zeit"] = f.LastWriteTime.ToString("dd.MM. HH:mm", System.Globalization.CultureInfo.InvariantCulture) })]),
        };
    }

    private static JsonObject LoadReplay(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxReplayBytes || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject data)
            {
                return new JsonObject { ["typ"] = "replay", ["fehler"] = "Kein gültiges Replay." };
            }

            return new JsonObject { ["typ"] = "replay", ["daten"] = data, ["datei"] = Path.GetFileName(path) };
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new JsonObject { ["typ"] = "replay", ["fehler"] = ex.Message };
        }
    }

    /// <summary>
    /// Rangliste (A5): Anfrage der Seite an den Arena-Server (die Seite selbst darf http-Server nicht erreichen).
    /// Nur die drei Ranglisten-Pfade, Server der Reihe nach wie beim Internet-Spiel.
    /// </summary>
    private async Task ServerRequestAsync(JsonObject message, Action<JsonObject> post)
    {
        var request = message["anfrage"]?.DeepClone();
        var path = (string?)message["pfad"] ?? "";
        var post_ = (string?)message["methode"] == "POST";
        if (!(path == "/api/spieler" || path == "/api/ergebnis" || path.StartsWith("/api/rangliste?", StringComparison.Ordinal)))
        {
            post(new JsonObject { ["typ"] = "serverAntwort", ["anfrage"] = request, ["fehler"] = "Pfad nicht erlaubt." });
            return;
        }

        string? lastError = "Kein Arena-Server eingetragen (Einstellungen → Tools im Chat → Arena).";
        foreach (var server in settings.Current.Arena.RelayServers.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            try
            {
                var uri = new Uri(new Uri(server.Trim().TrimEnd('/') + "/"), path.TrimStart('/'));
                using var response = post_
                    ? await Http.PostAsync(uri, new System.Net.Http.StringContent(message["body"]?.ToJsonString() ?? "{}", System.Text.Encoding.UTF8, "application/json"))
                    : await Http.GetAsync(uri);
                var text = await response.Content.ReadAsStringAsync();
                if (JsonNode.Parse(text) is JsonObject data)
                {
                    post(new JsonObject { ["typ"] = "serverAntwort", ["anfrage"] = request, ["daten"] = data, ["server"] = server });
                    return;
                }

                lastError = $"{server}: unerwartete Antwort";
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or JsonException or UriFormatException)
            {
                lastError = $"{server}: {ex.Message}";
            }
        }

        post(new JsonObject { ["typ"] = "serverAntwort", ["anfrage"] = request, ["fehler"] = lastError });
    }

    /// <summary>Nachrichten aus dem Netz gehen an die Seite (immer an die zuletzt geladene).</summary>
    private void BindNetwork(Action<JsonObject> post)
    {
        if (_post is null)
        {
            _network.MessageReceived += (from, message) => _post?.Invoke(new JsonObject { ["typ"] = "netz", ["von"] = from, ["nachricht"] = message });
            _network.Disconnected += from => _post?.Invoke(new JsonObject { ["typ"] = "netz", ["von"] = from, ["nachricht"] = new JsonObject { ["typ"] = "weg" } });
        }

        _post = post;
    }

    private void Network(Action<JsonObject> post, Func<JsonObject?> action)
    {
        try
        {
            if (action() is { } reply)
            {
                post(reply);
            }
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or InvalidOperationException or IOException)
        {
            logger.LogWarning(ex, "Arena: Netz-Fehler.");
            post(new JsonObject { ["typ"] = "netzStatus", ["rolle"] = null, ["fehler"] = ex.Message });
        }
    }

    /// <summary>Gefundene Räume jede Sekunde an die Seite, bis man beitritt oder aufhört.</summary>
    private void StartRoomLoop(Action<JsonObject> post)
    {
        _roomLoop?.Cancel();
        _roomLoop = new CancellationTokenSource();
        var token = _roomLoop.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                post(new JsonObject
                {
                    ["typ"] = "raeume",
                    ["liste"] = new JsonArray([.. _network.Rooms.Select(r => (JsonNode?)new JsonObject
                    {
                        ["name"] = r.Name, ["adresse"] = r.Address, ["port"] = r.Port, ["spieler"] = r.Players, ["max"] = r.Max,
                    })]),
                });
                await Task.Delay(1000, CancellationToken.None);
            }
        }, token);
    }

    /// <summary>KI-Taktik im Kampf (A2). Immer nur eine Frage gleichzeitig; ist die KI beschäftigt, wird diese Runde ausgelassen.</summary>
    private async Task TacticAsync(JsonObject message, Action<JsonObject> post)
    {
        var slot = (int?)message["slot"] ?? 0;
        var kiId = (string?)message["ki"];
        var ki = kiId == "arena" ? ArenaModel : kis.Find(kiId);
        if (ki is null || message["lage"] is not JsonObject situation || !await _thinking.WaitAsync(0))
        {
            post(new JsonObject { ["typ"] = "taktik", ["slot"] = slot, ["keine"] = true });
            return;
        }

        try
        {
            var tactician = new ArenaTactician((request, ct) => engines.StreamAsync(request, null, ct));
            var started = DateTime.UtcNow;
            var tactic = await Task.Run(() => tactician.DecideAsync(ki, (string?)message["name"] ?? "Bot", (JsonObject)situation.DeepClone(), CancellationToken.None));
            post(tactic is null
                ? new JsonObject { ["typ"] = "taktik", ["slot"] = slot, ["keine"] = true }
                : new JsonObject
                {
                    ["typ"] = "taktik", ["slot"] = slot, ["taktik"] = tactic.Tactic, ["tempo"] = tactic.Speed, ["kommentar"] = tactic.Comment,
                    ["ms"] = (int)(DateTime.UtcNow - started).TotalMilliseconds, ["match"] = message["match"]?.DeepClone(),
                });
        }
        catch (Exception ex) when (ex is InferenceException or IOException)
        {
            logger.LogWarning(ex, "Arena: Taktik fehlgeschlagen.");
            post(new JsonObject { ["typ"] = "taktik", ["slot"] = slot, ["keine"] = true });
        }
        finally
        {
            _thinking.Release();
        }
    }

    private static JsonObject Error(int slot, string text) => new() { ["typ"] = "fehler", ["slot"] = slot, ["text"] = text };
}
