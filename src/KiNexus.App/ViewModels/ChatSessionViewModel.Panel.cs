using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Tools;

namespace KiNexus.App.ViewModels;

/// <summary>Eine Zeile „Umgebung“ in der Seitenleiste, z.B. „Kontext: 16'384 Token“.</summary>
public sealed record EnvironmentItem(string Label, string Value, string ToolTip = "");

/// <summary>
/// Seitenleiste des Chats (wie in Claude Code): Umgebung, Tools, Kontext und Komprimieren (Bauplan W1, C1, C2).
/// </summary>
public sealed partial class ChatSessionViewModel
{
    /// <summary>Kurz für den Knopf unter dem Eingabefeld: wann Tools nachfragen.</summary>
    public string ConfirmModeText => _settings.Current.Tools.ConfirmMode switch
    {
        ConfirmModes.Auto => "Nachfragen: Auto",
        ConfirmModes.Always => "Immer erlauben",
        _ => "Nachfragen: Manuell",
    };

    /// <summary>Wechselt Manuell → Auto → Immer erlauben → Manuell (gilt für alle Chats, wie in den Einstellungen).</summary>
    [RelayCommand]
    private async Task CycleConfirmModeAsync()
    {
        var settings = Core.JsonDefaults.Clone(_settings.Current);
        settings.Tools.ConfirmMode = settings.Tools.ConfirmMode switch
        {
            ConfirmModes.Manual => ConfirmModes.Auto,
            ConfirmModes.Auto => ConfirmModes.Always,
            _ => ConfirmModes.Manual,
        };
        await _settings.SaveAsync(settings, CancellationToken.None).ConfigureAwait(true);
        OnPropertyChanged(nameof(ConfirmModeText));
    }

    private ToolRunViewModel? _currentTool;

    /// <summary>Alle Tools zum Ein- und Ausschalten. Gespeichert pro Chat.</summary>
    public ObservableCollection<ToolToggleViewModel> Tools { get; } = [];

    public bool HasTools => Tools.Count > 0;

    /// <summary>Die Tools in Gruppen fürs +-Menü.</summary>
    public IReadOnlyList<ToolCategoryViewModel> ToolCategories { get; private set; } = [];

    [ObservableProperty] private ToolCategoryViewModel? _selectedToolCategory;

    [RelayCommand]
    private void SelectToolCategory(ToolCategoryViewModel? category) => SelectedToolCategory = category;

    [ObservableProperty] private bool _isSidePanelOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasToolsProblem))]
    private string _toolsProblem = "";

    public bool HasToolsProblem => ToolsProblem.Length > 0;

    /// <summary>Kurz für die Eingabezeile, z.B. „Websuche, Bild“.</summary>
    public string ActiveToolsText => string.Join(", ", Tools.Where(t => t.IsOn).Select(t => t.DisplayName));

    public bool HasActiveTools => Tools.Any(t => t.IsOn);

    // ------------------------------------------------------------------ Tools

    private void InitializeTools()
    {
        _chats.Confirm = ConfirmOnUiAsync;
        foreach (var tool in _chats.Tools?.All ?? [])
        {
            Tools.Add(new ToolToggleViewModel(tool, OnToolToggled));
        }

        ToolCategories = ToolCategoryViewModel.Build(Tools);
        SelectedToolCategory = ToolCategories.FirstOrDefault();
        OnPropertyChanged(nameof(HasTools));
        OnPropertyChanged(nameof(ToolCategories));
    }

    partial void OnSelectedToolCategoryChanged(ToolCategoryViewModel? value)
    {
        foreach (var category in ToolCategories)
        {
            category.IsSelected = ReferenceEquals(category, value);
        }
    }

    private void SyncToolsFromChat(ChatRecord chat)
    {
        foreach (var toggle in Tools)
        {
            toggle.SetSilently(chat.Tools.Contains(toggle.Name, StringComparer.OrdinalIgnoreCase));
        }

        OnPropertyChanged(nameof(ActiveToolsText));
        OnPropertyChanged(nameof(HasActiveTools));
    }

    private List<string> SelectedToolNames() => [.. Tools.Where(t => t.IsOn).Select(t => t.Name)];

    private void OnToolToggled(ToolToggleViewModel toggle)
    {
        OnPropertyChanged(nameof(EnvironmentItems));
        OnPropertyChanged(nameof(ActiveToolsText));
        OnPropertyChanged(nameof(HasActiveTools));
        if (Chat is { } chat)
        {
            Chat = chat with { Tools = SelectedToolNames() };
            _ = _chats.UpdateChatAsync(Chat, CancellationToken.None);
        }

        _ = RefreshContextAsync();
    }

    /// <summary>Ein Tool per Name ein- oder ausschalten (Terminal: /tool websuche). Gibt eine Meldung zurück.</summary>
    public string ToggleTool(string name)
    {
        var toggle = Tools.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                               || t.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (toggle is null)
        {
            return $"Das Tool \"{name}\" gibt es nicht. Vorhanden: {string.Join(", ", Tools.Select(t => t.Name))}.";
        }

        if (!toggle.IsOn && !toggle.IsAvailable)
        {
            return $"{toggle.DisplayName} geht gerade nicht: {toggle.Problem}";
        }

        toggle.IsOn = !toggle.IsOn;
        return $"{toggle.DisplayName} ist jetzt {(toggle.IsOn ? "an" : "aus")}.";
    }

    private void RefreshToolAvailability()
    {
        var kiProblem = Ki is null ? "Keine KI gewählt." : ToolRegistry.KiProblem(Ki);
        ToolsProblem = kiProblem ?? "";
        foreach (var toggle in Tools)
        {
            toggle.Problem = kiProblem ?? (Ki is null ? "" : toggle.Tool.Unavailable(Ki) ?? "");
        }
    }

    /// <summary>Rückfrage eines Tools (läuft im Hintergrund) als Dialog im UI-Thread.</summary>
    private Task<bool> ConfirmOnUiAsync(string title, string message, string confirmText)
    {
        var dispatcher = Application.Current?.Dispatcher;
        return dispatcher is null
            ? Task.FromResult(false)
            : dispatcher.InvokeAsync(() => _dialogs.Confirm(title, message, confirmText)).Task;
    }

    // ------------------------------------------------------------------ Seitenleiste

    [RelayCommand]
    private void ToggleSidePanel() => IsSidePanelOpen = !IsSidePanelOpen;

    partial void OnIsSidePanelOpenChanged(bool value)
    {
        if (value)
        {
            _ = RefreshContextAsync();
        }
    }

    /// <summary>Was für diesen Chat festgelegt ist: KI, Modell, Kontext, Thinking, Dateien-Ordner, Suche.</summary>
    public IReadOnlyList<EnvironmentItem> EnvironmentItems
    {
        get
        {
            if (Ki is not { } ki)
            {
                return [new EnvironmentItem("KI", "keine gewählt")];
            }

            var p = ki.Parameters;
            var model = ki.Engine == EngineKind.Ollama
                ? ki.BaseModel.OllamaName ?? "?"
                : Path.GetFileName(ki.BaseModel.Path ?? "") is { Length: > 0 } file ? file : "?";
            var folders = _chats.Tools?.All.OfType<FileTool>().FirstOrDefault()?.Roots ?? [];
            return
            [
                new EnvironmentItem("KI", ki.DisplayName, ki.Description),
                new EnvironmentItem("Modell", model, ki.BaseModel.Path ?? ""),
                new EnvironmentItem("Engine", ki.Engine == EngineKind.Ollama ? "Ollama" : "llama.cpp"),
                new EnvironmentItem("Kontext", Number(p.ContextLength) + " Token"),
                new EnvironmentItem("Antwort max.", Number(p.MaxTokens) + " Token"),
                new EnvironmentItem("Temperatur", p.Temperature?.ToString("0.##", CultureInfo.InvariantCulture) ?? "Standard"),
                new EnvironmentItem("Thinking", ThinkEnabled ? "an" : "aus"),
                new EnvironmentItem("Systemprompt", string.IsNullOrWhiteSpace(ki.SystemPrompt) ? "leer" : $"{ki.SystemPrompt.Trim().Length} Zeichen",
                    Short(ki.SystemPrompt, 600)),
                new EnvironmentItem("Tools", HasActiveTools ? ActiveToolsText : "keine (über + einschalten)"),
                new EnvironmentItem("Websuche", "DuckDuckGo (nur Suchbegriffe gehen raus)"),
                new EnvironmentItem("Dateien-Ordner", $"{folders.Count} Ordner", string.Join("\n", folders)),
            ];
        }
    }

    // ------------------------------------------------------------------ Kontext (C1)

    [ObservableProperty] private IReadOnlyList<ContextPartViewModel> _contextParts = [];
    [ObservableProperty] private string _contextSummaryText = "";
    [ObservableProperty] private string _contextDetailText = "";
    [ObservableProperty] private bool _shouldCompact;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompactCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearSummaryCommand))]
    private bool _isCompacting;

    public string SummaryText => Chat?.Summary ?? "";

    public bool HasSummary => Chat?.IsCompacted == true;

    partial void OnChatChanged(ChatRecord? value)
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(HasSummary));
        CompactCommand.NotifyCanExecuteChanged();
        ClearSummaryCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Rechnet die Kontext-Übersicht neu (nach jeder Antwort, Tool-Wechsel, KI-Wechsel, Komprimieren).</summary>
    public async Task RefreshContextAsync()
    {
        if (Ki is not { } ki)
        {
            ContextParts = [];
            ContextSummaryText = "Keine KI gewählt.";
            ContextDetailText = "";
            return;
        }

        var chat = Chat ?? new ChatRecord(0, ChatRecord.DefaultTitle, ki.Id, DateTimeOffset.Now, DateTimeOffset.Now, ThinkEnabled, null)
        {
            Tools = SelectedToolNames(),
        };
        try
        {
            var breakdown = await _chats.DescribeContextAsync(chat, ki, CancellationToken.None);
            ContextParts = ContextPartViewModel.From(breakdown);
            ContextSummaryText = string.Create(CultureInfo.InvariantCulture,
                $"{Number(breakdown.Used)} von {Number(breakdown.ContextLength)} Token belegt ({breakdown.UsedShare * 100:0} %)");
            var lines = new List<string> { $"{breakdown.MessagesInContext} Nachrichten im Kontext" };
            if (breakdown.MessagesSummarized > 0)
            {
                lines.Add($"{breakdown.MessagesSummarized} zusammengefasst");
            }

            if (breakdown.MessagesDropped > 0)
            {
                lines.Add($"{breakdown.MessagesDropped} passen nicht mehr hinein");
            }

            if (breakdown.LastMeasured is int measured)
            {
                lines.Add($"zuletzt gemessen: {Number(measured)} Token");
            }

            ContextDetailText = string.Join(" · ", lines);
            ShouldCompact = breakdown.ShouldCompact;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            ContextSummaryText = "Kontext unbekannt: " + ex.Message;
        }

        OnPropertyChanged(nameof(EnvironmentItems));
    }

    // ------------------------------------------------------------------ Komprimieren (C2)

    [RelayCommand(CanExecute = nameof(CanCompact))]
    private async Task CompactAsync()
    {
        if (Chat is not { } chat || Ki is not { } ki)
        {
            return;
        }

        IsCompacting = true;
        IsBusy = true;
        ErrorText = "";
        StatusText = "Komprimiert den Verlauf …";
        using var cts = new CancellationTokenSource();
        _turn = cts;
        try
        {
            Chat = await _chats.CompactAsync(chat, ki, Progress(), cts.Token);
            StatusText = "";
            ContextHint = "Komprimiert: Ältere Nachrichten gehen nur noch als Zusammenfassung ans Modell. Im Chat bleiben sie sichtbar.";
        }
        catch (Exception ex) when (ex is InferenceException or IOException or OperationCanceledException or System.Net.Http.HttpRequestException)
        {
            StatusText = "";
            ErrorText = ex is OperationCanceledException ? "Komprimieren abgebrochen." : ex.Message;
        }
        finally
        {
            _turn = null;
            IsBusy = false;
            IsCompacting = false;
            await RefreshContextAsync();
        }
    }

    private bool CanCompact() => !IsBusy && !IsCompacting && Chat is not null && Ki is not null && Messages.Count > Compaction.DefaultKeepMessages;

    [RelayCommand(CanExecute = nameof(CanClearSummary))]
    private async Task ClearSummaryAsync()
    {
        if (Chat is not { } chat)
        {
            return;
        }

        if (!_dialogs.Confirm("Zusammenfassung verwerfen", "Danach geht wieder der ganze Verlauf ans Modell, soweit er in den Kontext passt.", "Verwerfen"))
        {
            return;
        }

        Chat = await _chats.ClearSummaryAsync(chat, CancellationToken.None);
        await RefreshContextAsync();
    }

    private bool CanClearSummary() => !IsCompacting && Chat?.IsCompacted == true;

    partial void OnIsBusyChanged(bool value) => CompactCommand.NotifyCanExecuteChanged();

    // ------------------------------------------------------------------ Hilfen

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture).Replace(",", "'", StringComparison.Ordinal);

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max] + " …";
}
