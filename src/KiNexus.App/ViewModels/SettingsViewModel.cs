using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core;
using KiNexus.Core.Hardware;
using KiNexus.Core.Kis;
using KiNexus.Core.Knowledge;
using KiNexus.Core.Tools;
using KiNexus.Core.Paths;
using KiNexus.Core.Settings;
using KiNexus.Engines.Updates;
using KiNexus.Engines.Voice;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>Eine fertige Akzentfarbe zum Anklicken.</summary>
public sealed record AccentPreset(string Name, string Hex);

/// <summary>Ein Eintrag in der Auswahl "Standard-KI". Leere Id = keine feste Standard-KI.</summary>
public sealed record KiChoice(string Id, string Name);

/// <summary>Ein Eintrag in einer Auswahl: gespeicherter Wert und Anzeige. Leerer Wert = Standard.</summary>
public sealed record SettingChoice(string Value, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Logik des Einstellungs-Dialogs (Zahnrad).
/// Arbeitet mit einer Kopie. Erst "Speichern" übernimmt die Werte.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly AppPaths _paths;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly KnowledgeBase _knowledge;

    public SettingsViewModel(ISettingsService settings, IDialogService dialogs, IShellService shell, AppPaths paths, IKiRegistry kis, IHardwareDetector hardware,
        KnowledgeBase knowledge, ILogger<SettingsViewModel> logger, KiNexus.Core.Tools.RecipeTool? recipes = null)
    {
        _recipes = recipes;
        _recipeFolder = System.IO.Path.Combine(paths.DataDirectory, "rezepte");
        LoadRecipes();
        _knowledge = knowledge;
        Hardware = hardware.Current;
        HardwareFeatures = Hardware.Features();
        EngineBuildText = LlamaBuild.Describe(LlamaBuild.Read(paths.Resolve(settings.Current.Paths.Engines)), Hardware);
        _settings = settings;
        _dialogs = dialogs;
        _shell = shell;
        _paths = paths;
        _logger = logger;
        KiChoices = [new KiChoice("", "Erste in der Liste"), .. KiRegistry.SortForDisplay(kis.All, settings.Current.EngineOrder).Select(k => new KiChoice(k.Id, $"{k.DisplayName} ({k.EngineLabel})"))];
        _voice = VoiceInstallation.For(paths, paths.Resolve(settings.Current.Paths.Models));
        VoiceChoices = [.. _voice.Voices().Select(v => new SettingChoice(v, VoiceInstallation.DisplayName(v)))];
        WhisperChoices = [.. _voice.WhisperModels().Select(m => new SettingChoice(m, WhisperLabel(m)))];
        LoadFrom(settings.Current);
        VoiceSetupHint = _voice.Problem(settings.Current.Voice) ?? "";
        KnowledgeModelHint = knowledge.ModelProblem() ?? "";
        _ = LoadMicrophonesAsync();
        _ = RefreshKnowledgeStatusAsync();
    }

    /// <summary>Wird nach erfolgreichem Speichern ausgelöst. Dann geht der Dialog zu.</summary>
    public event EventHandler? Saved;

    public string VersionText => $"KI-Nexus {AppInfo.Version}";

    /// <summary>Dein Laptop: Grafikkarte, Prozessor, RAM (einmal beim Start erkannt).</summary>
    public HardwareInfo Hardware { get; }

    public string HardwareDescription => Hardware.Describe();

    /// <summary>Was in KI-Nexus auf diesem Laptop geht (Chat, Bild, Video, Training), mit Grund.</summary>
    public IReadOnlyList<FeatureSupport> HardwareFeatures { get; }

    /// <summary>z.B. "llama.cpp b11960, CUDA 13.4 – passt zu deinem Laptop."</summary>
    public string EngineBuildText { get; }

    [RelayCommand]
    private void CopyHardware() => _shell.CopyText(HardwareDescription + Environment.NewLine + string.Join(Environment.NewLine,
        HardwareFeatures.Select(f => $"{f.Symbol} {f.Feature}: {f.Detail}")) + Environment.NewLine + EngineBuildText);
    public string DataDirectory => _paths.DataDirectory;

    public IReadOnlyList<AccentPreset> AccentPresets { get; } =
    [
        new("Cyan", "#00E5FF"),
        new("Violett", "#B388FF"),
        new("Mint", "#4DFFB8"),
        new("Magenta", "#FF4FD8"),
        new("Orange", "#FFAB40"),
    ];

    public IReadOnlyList<KiChoice> KiChoices { get; }

    // ----------------------------------------------------------- Sprache

    private readonly VoiceInstallation _voice;

    /// <summary>Mikrofone kommen vom Sprach-Worker (dauert ca. 1 s). Leerer Wert = Windows-Standard.</summary>
    public ObservableCollection<SettingChoice> MicrophoneChoices { get; } = [new("", "Windows-Standard")];

    public IReadOnlyList<SettingChoice> VoiceChoices { get; }

    /// <summary>Den Gesprächsmodus gibt es nur mit dem privaten Fun-Modul. Ohne ihn sind die Sprach-Einstellungen versteckt.</summary>
    public bool HasConversation => Modules.AppModules.HasConversation;

    public IReadOnlyList<SettingChoice> WhisperChoices { get; }

    public IReadOnlyList<SettingChoice> PushToTalkKeyChoices { get; } =
    [
        new("Space", "Leertaste"),
        new("RightCtrl", "Rechte Strg-Taste"),
        new("F8", "F8"),
        new("F9", "F9"),
        new("F10", "F10"),
    ];

    /// <summary>Sprechtempo (length_scale von Piper). Grösser = ruhiger.</summary>
    public IReadOnlyList<SettingChoice> TempoChoices { get; } =
    [
        new("0.9", "Schneller"),
        new("1", "Normal"),
        new("1.1", "Ruhig"),
        new("1.25", "Langsam"),
    ];

    public IReadOnlyList<SettingChoice> SilenceChoices { get; } =
    [
        new("500", "0.5 Sekunden (schnell, unterbricht dich eher)"),
        new("800", "0.8 Sekunden (Standard)"),
        new("1200", "1.2 Sekunden"),
        new("2000", "2 Sekunden (für lange Denkpausen)"),
    ];

    [ObservableProperty] private string _microphone = "";
    [ObservableProperty] private string _voiceName = "";
    [ObservableProperty] private string _whisperModel = "";
    [ObservableProperty] private ComputeDevice _speechRecognitionDevice;
    [ObservableProperty] private string _pushToTalkKey = "";
    [ObservableProperty] private string _silenceMs = "";
    [ObservableProperty] private string _tempo = "";
    [ObservableProperty] private bool _shortSpokenAnswers;
    [ObservableProperty] private bool _bargeIn;
    [ObservableProperty] private bool _autoListen;

    /// <summary>Was für die Sprache noch fehlt (z.B. "setup-voice.ps1 ausführen"). Leer = alles da.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVoiceSetupHint))]
    private string _voiceSetupHint = "";

    public bool HasVoiceSetupHint => VoiceSetupHint.Length > 0;

    private async Task LoadMicrophonesAsync()
    {
        if (!File.Exists(_voice.PythonExe))
        {
            return;
        }

        try
        {
            var microphones = await VoiceWorker.ListMicrophonesAsync(_voice, CancellationToken.None);
            var selected = Microphone;
            foreach (var name in microphones.Items.Where(n => MicrophoneChoices.All(c => c.Value != n)))
            {
                MicrophoneChoices.Add(new SettingChoice(name, name));
            }

            // Die Auswahl neu setzen, jetzt wo der Eintrag in der Liste steht.
            Microphone = "";
            Microphone = selected;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            _logger.LogWarning(ex, "Mikrofone konnten nicht aufgelistet werden.");
        }
    }

    private static string WhisperLabel(string model) => model switch
    {
        "large-v3-turbo" => "large-v3-turbo (beste Erkennung, ca. 3 s pro Satz auf der CPU)",
        "small" => "small (schneller, ca. 1 s, mehr Fehler)",
        _ => model,
    };

    [ObservableProperty] private string _defaultKiId = "";
    [ObservableProperty] private string _accentColor = "";
    [ObservableProperty] private ChatStyle _defaultChatStyle;
    [ObservableProperty] private EngineOrder _engineOrder;
    [ObservableProperty] private string _modelsPath = "";
    [ObservableProperty] private string _enginesPath = "";
    [ObservableProperty] private string _openWebUiDataPath = "";
    [ObservableProperty] private string _llamaServerPort = "";
    [ObservableProperty] private string _ollamaPort = "";
    [ObservableProperty] private string _openWebUiPort = "";
    [ObservableProperty] private bool _generateChatTitles;
    [ObservableProperty] private bool _stopOpenWebUiOnExit;
    [ObservableProperty] private string _openWebUiVersion = "";

    // ----------------------------------------------------------- Tools (W1)

    /// <summary>Ordner, in denen das Tool „Dateien“ zusätzlich zum Arbeitsordner lesen und schreiben darf.</summary>
    public ObservableCollection<string> AllowedFolders { get; } = [];

    [ObservableProperty] private string _toolMaxSteps = "8";

    [ObservableProperty] private string _confirmMode = ConfirmModes.Manual;
    [ObservableProperty] private bool _desktopSafeguards = true;

    /// <summary>Arena-Server fürs Internet (A4), eine Adresse pro Zeile.</summary>
    [ObservableProperty] private string _arenaServers = "";

    public IReadOnlyList<SettingChoice> ConfirmModeChoices { get; } =
    [
        new(ConfirmModes.Manual, "Manuell: vor jeder Aktion fragen (Standard)"),
        new(ConfirmModes.Auto, "Auto: Harmloses selbst erlauben, Heikles fragen"),
        new(ConfirmModes.Always, "Immer erlauben: nie fragen (auch Kaufen/Senden)"),
    ];

    public IReadOnlyList<SettingChoice> ToolStepChoices { get; } =
    [
        new("4", "4 (schnell)"),
        new("8", "8 (Standard)"),
        new("12", "12 (gründlicher)"),
        new("20", "20 (sehr gründlich, braucht Zeit)"),
    ];

    public string WorkspaceFolder => System.IO.Path.Combine(_paths.DataDirectory, "arbeitsordner");

    [RelayCommand]
    private void AddAllowedFolder()
    {
        var picked = _dialogs.PickFolder("Ordner für das Tool Dateien freigeben", null);
        if (picked is not null && !AllowedFolders.Contains(picked, StringComparer.OrdinalIgnoreCase))
        {
            AllowedFolders.Add(picked);
        }
    }

    [RelayCommand]
    private void RemoveAllowedFolder(string folder) => AllowedFolders.Remove(folder);

    // ----------------------------------------------------------- Code ausführen (Bauplan Module N2)

    [ObservableProperty] private bool _codeAskBeforeRun = true;
    [ObservableProperty] private string _codeTimeout = "60";

    public IReadOnlyList<SettingChoice> CodeTimeoutChoices { get; } =
    [
        new("30", "30 Sekunden"),
        new("60", "1 Minute (Standard)"),
        new("180", "3 Minuten"),
        new("600", "10 Minuten"),
    ];

    public string CodeFolder => System.IO.Path.Combine(_paths.DataDirectory, "code");

    [RelayCommand]
    private void OpenCodeFolder()
    {
        System.IO.Directory.CreateDirectory(CodeFolder);
        _shell.OpenFolder(CodeFolder);
    }

    /// <summary>Alle weggeklickten Tipps wieder einblenden.</summary>
    [RelayCommand]
    private Task ResetTipsAsync() => Controls.Tip.ResetAsync();

    // ----------------------------------------------------------- Agenten-Rezepte (Bauplan W2)

    private readonly KiNexus.Core.Tools.RecipeTool? _recipes;
    private readonly string _recipeFolder;

    public ObservableCollection<KiNexus.Core.Tools.Recipe> Recipes { get; } = [];

    private void LoadRecipes()
    {
        Recipes.Clear();
        foreach (var recipe in _recipes?.LoadAll() ?? [])
        {
            Recipes.Add(recipe);
        }
    }

    [RelayCommand]
    private void NewRecipe()
    {
        var name = _dialogs.AskText("Neues Rezept", "Wie heisst das Rezept? (z.B. „Wochenbericht“)", "");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var file = System.IO.Path.Combine(_recipeFolder, new string([.. name.Trim().ToLowerInvariant().Select(c => invalid.Contains(c) || c == ' ' ? '-' : c)]) + ".md");
        System.IO.Directory.CreateDirectory(_recipeFolder);
        if (!System.IO.File.Exists(file))
        {
            System.IO.File.WriteAllText(file, KiNexus.Core.Tools.RecipeTool.Template(name.Trim()));
        }

        _shell.OpenFile(file);
        LoadRecipes();
    }

    /// <summary>Öffnet das Rezept zum Bearbeiten. Mitgelieferte werden zuerst nach data\rezepte kopiert (die Kopie gilt dann).</summary>
    [RelayCommand]
    private void EditRecipe(KiNexus.Core.Tools.Recipe recipe)
    {
        var file = recipe.Path;
        if (recipe.BuiltIn)
        {
            System.IO.Directory.CreateDirectory(_recipeFolder);
            file = System.IO.Path.Combine(_recipeFolder, System.IO.Path.GetFileName(recipe.Path));
            if (!System.IO.File.Exists(file))
            {
                System.IO.File.Copy(recipe.Path, file);
            }
        }

        _shell.OpenFile(file);
        LoadRecipes();
    }

    [RelayCommand]
    private void OpenRecipeFolder() => _shell.OpenFolder(_recipeFolder);

    [RelayCommand]
    private void ReloadRecipes() => LoadRecipes();

    // ----------------------------------------------------------- Externe Tools (MCP-Anschluss)

    public ObservableCollection<McpServerItemViewModel> McpServers { get; } = [];

    [ObservableProperty] private string _newMcpName = "";
    [ObservableProperty] private string _newMcpCommand = "";
    [ObservableProperty] private string _mcpHint = "";

    [RelayCommand]
    private void AddMcpServer()
    {
        var name = NewMcpName.Trim();
        if (name.Length == 0 || NewMcpCommand.Trim().Length == 0)
        {
            McpHint = "Name und Befehl (oder Adresse) angeben.";
            return;
        }

        if (McpServers.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            McpHint = $"Den Namen „{name}“ gibt es schon.";
            return;
        }

        var item = new McpServerItemViewModel { Name = name, Command = NewMcpCommand.Trim() };
        McpServers.Add(item);
        NewMcpName = "";
        NewMcpCommand = "";
        McpHint = "";
        item.TestCommand.Execute(null);
    }

    [RelayCommand]
    private void RemoveMcpServer(McpServerItemViewModel server) => McpServers.Remove(server);

    // ----------------------------------------------------------- Wissen (Bauplan Module N1)

    /// <summary>Ordner, die das Tool „Wissen“ einliest (nur lesen).</summary>
    public ObservableCollection<string> KnowledgeFolders { get; } = [];

    /// <summary>Was fehlt (z.B. das Embedding-Modell). Leer = alles da.</summary>
    public string KnowledgeModelHint { get; }

    public bool HasKnowledgeModelHint => KnowledgeModelHint.Length > 0;

    [ObservableProperty] private string _knowledgeStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(IndexKnowledgeCommand))]
    private bool _isIndexing;

    [RelayCommand]
    private void AddKnowledgeFolder()
    {
        var picked = _dialogs.PickFolder("Ordner für das Tool Wissen freigeben", null);
        if (picked is not null && !KnowledgeFolders.Contains(picked, StringComparer.OrdinalIgnoreCase))
        {
            KnowledgeFolders.Add(picked);
        }
    }

    [RelayCommand]
    private void RemoveKnowledgeFolder(string folder) => KnowledgeFolders.Remove(folder);

    private bool CanIndexKnowledge() => !IsIndexing && !HasKnowledgeModelHint;

    /// <summary>Liest die Ordner jetzt ein (sonst passiert das beim nächsten Gebrauch des Tools).</summary>
    [RelayCommand(CanExecute = nameof(CanIndexKnowledge))]
    private async Task IndexKnowledgeAsync()
    {
        IsIndexing = true;
        try
        {
            var progress = new Progress<string>(text => KnowledgeStatus = text);
            var update = await Task.Run(() => _knowledge.UpdateAsync(progress, CancellationToken.None, [.. KnowledgeFolders])).ConfigureAwait(true);
            await RefreshKnowledgeStatusAsync().ConfigureAwait(true);
            KnowledgeStatus = $"Fertig: {update}. {KnowledgeStatus}"
                + (update.Errors.Count > 0 ? $"{Environment.NewLine}Nicht lesbar:{string.Join("; ", update.Errors.Take(3))}{(update.Errors.Count > 3 ? " …" : "")}" : "");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Wissen einlesen fehlgeschlagen");
            KnowledgeStatus = $"Einlesen ging nicht: {e.Message}";
        }
        finally
        {
            IsIndexing = false;
        }
    }

    private async Task RefreshKnowledgeStatusAsync()
    {
        try
        {
            var status = await _knowledge.GetStatusAsync(CancellationToken.None).ConfigureAwait(true);
            KnowledgeStatus = status.Files == 0 && status.Failed == 0
                ? "Noch nichts eingelesen."
                : $"Eingelesen: {status.Files} Dateien, {status.Chunks} Stellen{(status.Failed > 0 ? $", {status.Failed} nicht lesbar" : "")}.";
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Stand des Wissens nicht lesbar");
            KnowledgeStatus = "Stand nicht lesbar.";
        }
    }

    [RelayCommand]
    private void OpenWorkspace()
    {
        System.IO.Directory.CreateDirectory(WorkspaceFolder);
        _shell.OpenFolder(WorkspaceFolder);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _errorMessage = "";

    public bool HasError => ErrorMessage.Length > 0;

    // Bei jeder Änderung an einem prüfbaren Feld neu prüfen.
    partial void OnAccentColorChanged(string value) => Validate();
    partial void OnLlamaServerPortChanged(string value) => Validate();
    partial void OnOllamaPortChanged(string value) => Validate();
    partial void OnOpenWebUiPortChanged(string value) => Validate();
    partial void OnModelsPathChanged(string value) => Validate();
    partial void OnEnginesPathChanged(string value) => Validate();
    partial void OnOpenWebUiDataPathChanged(string value) => Validate();
    partial void OnOpenWebUiVersionChanged(string value) => Validate();

    [RelayCommand]
    private void SelectAccent(string hex) => AccentColor = hex;

    [RelayCommand]
    private void BrowseModels() => ModelsPath = PickFolder("Ordner für Modelle wählen", ModelsPath) ?? ModelsPath;

    [RelayCommand]
    private void BrowseEngines() => EnginesPath = PickFolder("Ordner für Engines wählen", EnginesPath) ?? EnginesPath;

    [RelayCommand]
    private void BrowseOpenWebUiData() => OpenWebUiDataPath = PickFolder("Daten-Ordner von Open WebUI wählen", OpenWebUiDataPath) ?? OpenWebUiDataPath;

    [RelayCommand]
    private void OpenDataFolder() => _shell.OpenFolder(_paths.DataDirectory);

    [RelayCommand]
    private void ResetToDefaults() => LoadFrom(new AppSettings());

    // ----------------------------------------------------------- Updates (nur auf Klick, nie beim Start)

    /// <summary>Wird ausgelöst, wenn das Update-Skript läuft. Dann schliesst sich die App, damit es die Dateien ersetzen kann.</summary>
    public event EventHandler? UpdateStarted;

    [ObservableProperty]
    private string _updateText = "Gesucht wird nur, wenn du klickst. KI-Nexus fragt dann GitHub nach der neuesten freigegebenen Version. "
        + "Dabei wird nichts von dir mitgeschickt.";

    [ObservableProperty] private string _updateNotes = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdatesCommand))]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private ReleaseInfo? _availableUpdate;

    public bool HasUpdate => AvailableUpdate is not null;

    public bool HasUpdateNotes => UpdateNotes.Length > 0;

    partial void OnUpdateNotesChanged(string value) => OnPropertyChanged(nameof(HasUpdateNotes));

    /// <summary>Ein Entwickler-Ordner (git clone): Dort aktualisiert man mit git pull, nicht mit dem Skript.</summary>
    public bool IsGitCheckout => UpdateClient.IsGitCheckout(_paths.Root);

    private bool CanCheckUpdates => !IsCheckingUpdates;

    [RelayCommand(CanExecute = nameof(CanCheckUpdates))]
    private async Task CheckUpdatesAsync()
    {
        IsCheckingUpdates = true;
        AvailableUpdate = null;
        UpdateNotes = "";
        UpdateText = "Frage GitHub …";
        try
        {
            using var client = new UpdateClient();
            var check = await client.CheckAsync(AppInfo.Version, CancellationToken.None);
            _logger.LogInformation("Update-Suche: {State} ({Message})", check.State, check.Message);
            UpdateText = check.Message;
            if (check is { State: UpdateState.Available, Release: { } release })
            {
                AvailableUpdate = release;
                UpdateNotes = ShortNotes(release.Notes);
                if (IsGitCheckout)
                {
                    UpdateText += " Du arbeitest mit git: Aktualisiere mit „git pull“ und starte dann Start-KI-Nexus.bat.";
                }
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private bool CanInstallUpdate => HasUpdate && !IsGitCheckout;

    /// <summary>
    /// Startet scripts\install.ps1 in einem eigenen Fenster und schliesst die App. Das Skript wartet, bis sie zu ist,
    /// ersetzt die Programmdateien (Daten, Modelle und KIs bleiben), baut die App neu und startet sie.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private void InstallUpdate()
    {
        if (AvailableUpdate is not { } release
            || !_dialogs.Confirm("KI-Nexus aktualisieren",
                $"KI-Nexus wird auf Version {release.Version.ToString(3)} aktualisiert. Die App schliesst sich, ein Fenster lädt die neue Version von GitHub, "
                + "baut sie und startet sie wieder (ca. 1 Minute). Deine Chats, Einstellungen, Modelle und KIs bleiben. "
                + "Ungespeicherte Einstellungen in diesem Fenster gehen verloren.", "Jetzt aktualisieren"))
        {
            return;
        }

        try
        {
            _shell.RunScriptInWindow(Path.Combine(_paths.Root, "scripts", "install.ps1"),
                $"-Path \"{_paths.Root}\" -Tag {release.Tag} -WaitForPid {Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}");
            _logger.LogInformation("Update auf {Tag} gestartet.", release.Tag);
            UpdateStarted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception)
        {
            UpdateText = "Das Update-Skript liess sich nicht starten: " + ex.Message;
        }
    }

    /// <summary>Die ersten Zeilen des Release-Texts, ohne Markdown-Zeichen.</summary>
    private static string ShortNotes(string notes)
    {
        var lines = notes.Replace("\r", "", StringComparison.Ordinal).Split('\n')
            .Select(l => l.Trim().TrimStart('#', ' ').Replace("**", "", StringComparison.Ordinal))
            .Where(l => l.Length > 0)
            .Take(12);
        return string.Join("\n", lines);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync(CancellationToken ct)
    {
        var updated = JsonDefaults.Clone(_settings.Current);
        ApplyTo(updated);

        try
        {
            await _settings.SaveAsync(updated, ct);
            Saved?.Invoke(this, EventArgs.Empty);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Einstellungen konnten nicht gespeichert werden.");
            ErrorMessage = $"Speichern fehlgeschlagen: {ex.Message}";
        }
    }

    private bool CanSave() => !HasError;

    private void LoadFrom(AppSettings settings)
    {
        DefaultKiId = KiChoices.FirstOrDefault(c => c.Id == settings.DefaultKiId)?.Id ?? "";
        AccentColor = settings.AccentColor;
        DefaultChatStyle = settings.DefaultChatStyle;
        EngineOrder = settings.EngineOrder;
        ModelsPath = settings.Paths.Models;
        EnginesPath = settings.Paths.Engines;
        OpenWebUiDataPath = settings.Paths.OpenWebUiData;
        LlamaServerPort = ToText(settings.Ports.LlamaServer);
        OllamaPort = ToText(settings.Ports.Ollama);
        OpenWebUiPort = ToText(settings.Ports.OpenWebUi);
        GenerateChatTitles = settings.BackgroundTasks.GenerateChatTitles;
        StopOpenWebUiOnExit = settings.OpenWebUi.StopOnExit;
        OpenWebUiVersion = settings.OpenWebUi.PinnedVersion ?? "";
        AllowedFolders.Clear();
        foreach (var folder in settings.Tools.AllowedFolders)
        {
            AllowedFolders.Add(folder);
        }

        CodeAskBeforeRun = settings.Tools.CodeAskBeforeRun;
        DesktopSafeguards = settings.Tools.DesktopSafeguards;
        ArenaServers = string.Join(Environment.NewLine, settings.Arena.RelayServers);
        ConfirmMode = ConfirmModeChoices.FirstOrDefault(c => c.Value == settings.Tools.ConfirmMode)?.Value ?? ConfirmModes.Manual;
        CodeTimeout = CodeTimeoutChoices.FirstOrDefault(c => c.Value == ToText(settings.Tools.CodeTimeoutSeconds))?.Value ?? "60";
        McpServers.Clear();
        foreach (var server in settings.Tools.McpServers)
        {
            McpServers.Add(McpServerItemViewModel.From(server));
        }

        KnowledgeFolders.Clear();
        foreach (var folder in settings.Tools.KnowledgeFolders)
        {
            KnowledgeFolders.Add(folder);
        }

        ToolMaxSteps = ToolStepChoices.FirstOrDefault(c => c.Value == ToText(settings.Tools.MaxSteps))?.Value ?? "8";

        var voice = settings.Voice;
        if (voice.Microphone is { Length: > 0 } mic && MicrophoneChoices.All(c => c.Value != mic))
        {
            // Gespeichertes Mikrofon, das gerade nicht angeschlossen ist: trotzdem anzeigen.
            MicrophoneChoices.Add(new SettingChoice(mic, mic + " (nicht gefunden)"));
        }

        Microphone = voice.Microphone ?? "";
        VoiceName = _voice.ChooseVoice(voice.Voice);
        WhisperModel = voice.WhisperModel;
        SpeechRecognitionDevice = voice.SpeechRecognitionDevice;
        PushToTalkKey = PushToTalkKeyChoices.Any(c => c.Value == voice.PushToTalkKey) ? voice.PushToTalkKey : "Space";
        SilenceMs = SilenceChoices.FirstOrDefault(c => c.Value == ToText(voice.SilenceMs))?.Value ?? "800";
        ShortSpokenAnswers = voice.ShortSpokenAnswers;
        Tempo = TempoChoices.FirstOrDefault(c => c.Value == voice.LengthScale.ToString(CultureInfo.InvariantCulture))?.Value ?? "1";
        BargeIn = voice.BargeIn;
        AutoListen = voice.AutoListen;
    }

    private void ApplyTo(AppSettings settings)
    {
        settings.DefaultKiId = DefaultKiId.Length == 0 ? null : DefaultKiId;
        settings.AccentColor = AccentColor.Trim();
        settings.DefaultChatStyle = DefaultChatStyle;
        settings.EngineOrder = EngineOrder;
        settings.Paths.Models = ModelsPath.Trim();
        settings.Paths.Engines = EnginesPath.Trim();
        settings.Paths.OpenWebUiData = OpenWebUiDataPath.Trim();
        settings.Ports.LlamaServer = int.Parse(LlamaServerPort, CultureInfo.InvariantCulture);
        settings.Ports.Ollama = int.Parse(OllamaPort, CultureInfo.InvariantCulture);
        settings.Ports.OpenWebUi = int.Parse(OpenWebUiPort, CultureInfo.InvariantCulture);
        settings.BackgroundTasks.GenerateChatTitles = GenerateChatTitles;
        settings.OpenWebUi.StopOnExit = StopOpenWebUiOnExit;
        settings.OpenWebUi.PinnedVersion = string.IsNullOrWhiteSpace(OpenWebUiVersion) ? null : OpenWebUiVersion.Trim();
        settings.Tools.AllowedFolders = [.. AllowedFolders];
        settings.Tools.KnowledgeFolders = [.. KnowledgeFolders];
        settings.Tools.McpServers = [.. McpServers.Select(s => s.ToConfig()).Where(s => s.Name.Length > 0 && s.Command.Length > 0)];
        settings.Tools.CodeAskBeforeRun = CodeAskBeforeRun;
        settings.Tools.ConfirmMode = ConfirmMode;
        settings.Tools.DesktopSafeguards = DesktopSafeguards;
        settings.Arena.RelayServers = [.. ArenaServers.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        settings.Tools.CodeTimeoutSeconds = int.Parse(CodeTimeout.Length == 0 ? "60" : CodeTimeout, CultureInfo.InvariantCulture);
        settings.Tools.MaxSteps = int.Parse(ToolMaxSteps.Length == 0 ? "8" : ToolMaxSteps, CultureInfo.InvariantCulture);
        settings.Tools.SearchProvider = "duckduckgo";

        settings.Voice.Microphone = Microphone.Length == 0 ? null : Microphone;
        settings.Voice.Voice = VoiceName.Length == 0 ? null : VoiceName;
        settings.Voice.WhisperModel = WhisperModel.Length == 0 ? new VoiceSettings().WhisperModel : WhisperModel;
        settings.Voice.SpeechRecognitionDevice = SpeechRecognitionDevice;
        settings.Voice.PushToTalkKey = PushToTalkKey;
        settings.Voice.SilenceMs = int.Parse(SilenceMs, CultureInfo.InvariantCulture);
        settings.Voice.ShortSpokenAnswers = ShortSpokenAnswers;
        settings.Voice.LengthScale = double.Parse(Tempo.Length == 0 ? "1" : Tempo, CultureInfo.InvariantCulture);
        settings.Voice.BargeIn = BargeIn;
        settings.Voice.AutoListen = AutoListen;
    }

    private void Validate()
    {
        ErrorMessage = FindFirstError() ?? "";
    }

    private string? FindFirstError()
    {
        if (!HexColor.TryParse(AccentColor, out _))
        {
            return "Die Akzentfarbe muss so aussehen: #00E5FF";
        }

        foreach (var (name, text) in new[] { ("llama-server", LlamaServerPort), ("Ollama", OllamaPort), ("Open WebUI", OpenWebUiPort) })
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || !SettingsValidator.IsValidPort(port))
            {
                return $"Der Port für {name} muss eine Zahl von {SettingsValidator.MinPort} bis {SettingsValidator.MaxPort} sein.";
            }
        }

        if (string.IsNullOrWhiteSpace(ModelsPath) || string.IsNullOrWhiteSpace(EnginesPath) || string.IsNullOrWhiteSpace(OpenWebUiDataPath))
        {
            return "Kein Pfad darf leer sein.";
        }

        if (!Engines.OpenWebUi.OpenWebUiCommand.IsValidVersion(OpenWebUiVersion))
        {
            return "Die feste Version von Open WebUI muss so aussehen: 0.12.5 (oder leer für die neueste).";
        }

        return null;
    }

    private string? PickFolder(string title, string currentPath)
    {
        var picked = _dialogs.PickFolder(title, _paths.Resolve(currentPath));
        return picked is null ? null : MakeRelativeIfInsideRoot(picked);
    }

    /// <summary>Pfade im Projektordner werden relativ gespeichert. So kann man den Ordner verschieben.</summary>
    private string MakeRelativeIfInsideRoot(string fullPath)
    {
        var relative = Path.GetRelativePath(_paths.Root, fullPath);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? fullPath : relative;
    }

    private static string ToText(int number) => number.ToString(CultureInfo.InvariantCulture);
}
