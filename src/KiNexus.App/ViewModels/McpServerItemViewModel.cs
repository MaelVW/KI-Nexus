using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Net.Http;
using KiNexus.Core.Mcp;

namespace KiNexus.App.ViewModels;

/// <summary>Ein MCP-Server in den Einstellungen (Tools → Externe Tools).</summary>
public sealed partial class McpServerItemViewModel : ObservableObject
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _command = "";
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _askBeforeCall = true;
    [ObservableProperty] private string _onlyTools = "";
    [ObservableProperty] private string _status = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    private bool _isTesting;

    public static McpServerItemViewModel From(McpServerConfig config) => new()
    {
        Name = config.Name,
        Command = config.Command,
        Enabled = config.Enabled,
        AskBeforeCall = config.AskBeforeCall,
        OnlyTools = config.OnlyTools,
    };

    public McpServerConfig ToConfig() => new()
    {
        Name = Name.Trim(),
        Command = Command.Trim(),
        Enabled = Enabled,
        AskBeforeCall = AskBeforeCall,
        OnlyTools = OnlyTools.Trim(),
    };

    private bool CanTest() => !IsTesting;

    /// <summary>Startet den Server kurz und zeigt seine Werkzeuge.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        IsTesting = true;
        Status = "Verbindet …";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var config = ToConfig();
            await using var client = await Task.Run(() => McpClient.ConnectAsync(config, Http, timeout.Token)).ConfigureAwait(true);
            var tools = (await client.ListToolsAsync(timeout.Token).ConfigureAwait(true)).Where(t => config.Allows(t.Name)).Select(t => t.Name).ToList();
            Status = tools.Count == 0
                ? "Verbunden, aber keine Werkzeuge."
                : $"Verbunden{(client.ServerName.Length > 0 ? $" ({client.ServerName})" : "")}: {tools.Count} Werkzeuge – {string.Join(", ", tools.Take(12))}{(tools.Count > 12 ? " …" : "")}";
        }
        catch (OperationCanceledException)
        {
            Status = "Keine Antwort innert 60 s.";
        }
        catch (Exception ex) when (ex is McpException or System.IO.IOException or System.Net.Http.HttpRequestException or System.ComponentModel.Win32Exception
            or System.Text.Json.JsonException or InvalidOperationException)
        {
            Status = $"Fehler: {ex.Message}";
        }
        finally
        {
            IsTesting = false;
        }
    }
}
