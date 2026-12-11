using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KiNexus.Core.Arena;

/// <summary>Ein Raum im Heimnetz, gefunden über UDP.</summary>
public sealed record ArenaRoom(string Name, string Address, int Port, int Players, int Max);

/// <summary>
/// Netz der Arena im Heimnetz (Bauplan A3). Nur Weiterleiten: Der Host nimmt Spieler per TCP an und reicht ihre Nachrichten
/// an die Seite weiter, die Seite (net.js) macht Lobby und Lockstep. Nachrichten sind JSON, eine pro Zeile, höchstens 64 KB.
/// Räume melden sich jede Sekunde per UDP-Broadcast. Nichts läuft, bevor jemand „Raum eröffnen“ oder „Suchen“ drückt.
/// </summary>
public sealed class ArenaNetwork : IDisposable
{
    public const int DiscoveryPort = 47820;
    public const int GamePort = 47821;
    public const int MaxLine = 64 * 1024;
    public const int MaxPlayers = 4;

    private readonly ConcurrentDictionary<string, Peer> _peers = new();
    private readonly ConcurrentDictionary<string, (ArenaRoom Room, DateTime Seen)> _rooms = new();
    private CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private Peer? _host;
    private int _nextId;

    /// <summary>Nachricht von einem Spieler ("p1" …) oder vom Host ("host"). Kommt auf einem Hintergrund-Thread.</summary>
    public event Action<string, JsonObject>? MessageReceived;

    /// <summary>Spieler ist weg (Verbindung zu). Beim Spieler: "host" = Verbindung zum Host verloren.</summary>
    public event Action<string>? Disconnected;

    public bool IsHosting => _listener is not null;

    public bool IsJoined => _host is not null;

    public IReadOnlyList<string> Players => [.. _peers.Keys.Order(StringComparer.Ordinal)];

    public IReadOnlyList<ArenaRoom> Rooms =>
        [.. _rooms.Values.Where(r => DateTime.UtcNow - r.Seen < TimeSpan.FromSeconds(4)).Select(r => r.Room).OrderBy(r => r.Name, StringComparer.Ordinal)];

    /// <summary>Raum eröffnen: Spieler annehmen und den Raum im Heimnetz melden.</summary>
    public void Host(string name, int port = GamePort, int discoveryPort = DiscoveryPort)
    {
        Stop();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        var token = _cts.Token;
        var actualPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(() => AcceptLoopAsync(_listener, token), token);
        _ = Task.Run(() => AnnounceLoopAsync(name, actualPort, discoveryPort, token), token);
    }

    public int HostPort => _listener is null ? 0 : ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Räume im Heimnetz suchen (hört auf UDP-Meldungen).</summary>
    public void Discover(int discoveryPort = DiscoveryPort)
    {
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            using var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var result = await udp.ReceiveAsync(token).ConfigureAwait(false);
                    if (result.Buffer.Length > 2048 || JsonNode.Parse(result.Buffer) is not JsonObject json || (string?)json["kinexus"] != "arena")
                    {
                        continue;
                    }

                    var room = new ArenaRoom(Clip((string?)json["name"] ?? "Raum", 32), result.RemoteEndPoint.Address.ToString(), (int?)json["port"] ?? GamePort,
                        (int?)json["spieler"] ?? 0, (int?)json["max"] ?? MaxPlayers);
                    _rooms[$"{room.Address}:{room.Port}"] = (room, DateTime.UtcNow);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is JsonException or SocketException or InvalidOperationException or FormatException)
                {
                    // fremdes oder kaputtes Paket: ignorieren
                }
            }
        }, token);
    }

    /// <summary>Einem Raum beitreten.</summary>
    public async Task JoinAsync(string address, int port, CancellationToken ct)
    {
        Stop();
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(address, port, ct).ConfigureAwait(false);
        _host = new Peer("host", client);
        _ = Task.Run(() => ReadLoopAsync(_host, _cts.Token), _cts.Token);
    }

    /// <summary>Senden. Host: an = Spieler-Id oder "alle". Spieler: immer an den Host.</summary>
    public void Send(string to, JsonObject message)
    {
        var line = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        if (line.Length > MaxLine)
        {
            throw new InvalidOperationException("Nachricht zu gross.");
        }

        if (_host is not null)
        {
            _host.Write(line);
        }
        else if (to == "alle")
        {
            foreach (var peer in _peers.Values)
            {
                peer.Write(line);
            }
        }
        else if (_peers.TryGetValue(to, out var peer))
        {
            peer.Write(line);
        }
    }

    /// <summary>Alles beenden: Raum, Verbindungen, Suche.</summary>
    public void Stop()
    {
        _cts.Cancel();
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        _listener?.Stop();
        _listener = null;
        foreach (var peer in _peers.Values)
        {
            peer.Dispose();
        }

        _peers.Clear();
        _host?.Dispose();
        _host = null;
        _rooms.Clear();
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                break;
            }

            if (_peers.Count >= MaxPlayers - 1)
            {
                client.Dispose();
                continue;
            }

            client.NoDelay = true;
            var peer = new Peer($"p{Interlocked.Increment(ref _nextId)}", client);
            _peers[peer.Id] = peer;
            _ = Task.Run(() => ReadLoopAsync(peer, ct), ct);
        }
    }

    private async Task AnnounceLoopAsync(string name, int port, int discoveryPort, CancellationToken ct)
    {
        using var udp = new UdpClient { EnableBroadcast = true };
        var target = new IPEndPoint(IPAddress.Broadcast, discoveryPort);
        while (!ct.IsCancellationRequested)
        {
            var json = new JsonObject { ["kinexus"] = "arena", ["name"] = Clip(name, 32), ["port"] = port, ["spieler"] = _peers.Count + 1, ["max"] = MaxPlayers };
            var bytes = Encoding.UTF8.GetBytes(json.ToJsonString());
            try
            {
                await udp.SendAsync(bytes, target, ct).ConfigureAwait(false);
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                await Task.Delay(2000, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ReadLoopAsync(Peer peer, CancellationToken ct)
    {
        try
        {
            var stream = peer.Client.GetStream();
            var buffer = new byte[8192];
            var line = new MemoryStream();
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                for (var i = 0; i < read; i++)
                {
                    if (buffer[i] != (byte)'\n')
                    {
                        line.WriteByte(buffer[i]);
                        if (line.Length > MaxLine)
                        {
                            return; // zu lange Zeile: Verbindung beenden
                        }

                        continue;
                    }

                    try
                    {
                        if (JsonNode.Parse(line.ToArray()) is JsonObject message)
                        {
                            MessageReceived?.Invoke(peer.Id, message);
                        }
                    }
                    catch (JsonException)
                    {
                        // kaputte Zeile überspringen
                    }

                    line.SetLength(0);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Verbindung zu
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _peers.TryRemove(peer.Id, out _);
                peer.Dispose();
                Disconnected?.Invoke(peer.Id);
            }
        }
    }

    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;

    private sealed class Peer(string id, TcpClient client) : IDisposable
    {
        private readonly Lock _write = new();

        public string Id { get; } = id;

        public TcpClient Client { get; } = client;

        public void Write(byte[] line)
        {
            lock (_write)
            {
                try
                {
                    Client.GetStream().Write(line);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // Gegenstelle weg: merkt die Leseschleife
                }
            }
        }

        public void Dispose() => Client.Dispose();
    }
}
