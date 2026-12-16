using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core;
using KiNexus.Core.Hardware;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Resources;
using KiNexus.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>
/// Logik des Hauptfensters: Tabs, Kopfleiste (KI-Auswahl, Ressourcen, Entladen) und Fenster-Zustand.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IChatShell
{
    private static readonly TimeSpan ResourceInterval = TimeSpan.FromSeconds(2);

    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly IKiRegistry _kis;
    private readonly EngineManager _engines;
    private readonly IResourceMonitor _resources;
    private readonly IHardwareDetector _hardware;
    private readonly ILogger<MainViewModel> _logger;
    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _shutdown = new();

    public MainViewModel(
        ISettingsService settings,
        IDialogService dialogs,
        IKiRegistry kis,
        EngineManager engines,
        IResourceMonitor resources,
        IHardwareDetector hardware,
        ChatSessionViewModel session,
        ChatListViewModel chatList,
        CreateHubViewModel createHub,
        TuningViewModel tuning,
        TrainingViewModel training,
        SystemPromptViewModel systemPrompt,
        OpenWebUiViewModel openWebUi,
        VideoViewModel video,
        MixerViewModel mixer,
        ArenaViewModel arena,
        IServiceProvider services,
        ILogger<MainViewModel> logger)
    {
        _settings = settings;
        _dialogs = dialogs;
        _kis = kis;
        OpenWebUi = openWebUi;
        _engines = engines;
        _resources = resources;
        _hardware = hardware;
        _logger = logger;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();

        var conversation = Modules.AppModules.Loaded.Select(module => module.CreateChatConversation(services, session)).FirstOrDefault(c => c is not null);
        Chat = new ChatTabViewModel(settings.Current.DefaultChatStyle, session, chatList, new TerminalViewModel(session, this), conversation);
        Tabs =
        [
            Chat,
            tuning,
            training,
            systemPrompt,
            createHub,
            video,
            mixer,
            arena,
            .. Modules.AppModules.Loaded.SelectMany(module => module.CreateTabs(services, this)),
            .. LoadModTabs(services),
        ];
        createHub.Shell = this;
        training.Shell = this;
        video.Shell = this;
        Training = training;
        Video = video;
        Mixer = mixer;
        mixer.Shell = this;
        _selectedTab = Tabs.FirstOrDefault(tab => tab.Id == settings.Current.Window.LastTab) ?? Chat;
        if (_selectedTab == createHub)
        {
            _ = createHub.RefreshPageAsync();
        }

        Kis = new ObservableCollection<KiProfile>(KiRegistry.SortForDisplay(kis.All, settings.Current.EngineOrder));
        SelectedKi = kis.Find(settings.Current.DefaultKiId) ?? Kis.FirstOrDefault();
        (_selectedTab as KiEditorTabViewModel)?.Activate(SelectedKi);
        if (_selectedTab == training)
        {
            _ = training.ActivateAsync();
        }

        if (_selectedTab == video)
        {
            _ = video.ActivateAsync();
        }

        // Öffnet man einen alten Chat, wechselt die Kopfleiste zur KI dieses Chats.
        session.ChatOpened += (_, _) =>
        {
            if (session.Chat?.KiId is { } kiId && Kis.FirstOrDefault(k => k.Id == kiId) is { } chatKi)
            {
                SelectedKi = chatKi;
            }
        };

        // Neue oder gelöschte KIs (Create-Hub) sofort in der Auswahl zeigen.
        kis.Changed += (_, _) => _ui.Post(_ => RefreshKis(), null);

        _engines.StateChanged += (_, _) => _ui.Post(_ => UpdateEngineState(), null);
        UpdateEngineState();
        _ = RunResourceLoopAsync(_shutdown.Token);
        _ = chatList.InitializeAsync();
    }

    public string AppVersion { get; } = AppInfo.Version;

    /// <summary>Erweiterungen, die nicht geladen wurden (für einen Hinweis nach dem Start). Leer = alles gut.</summary>
    public IReadOnlyList<KiNexus.Core.Mods.ModProblem> ModProblems { get; private set; } = [];

    /// <summary>Erweiterungen aus &lt;KI-Nexus&gt;/mods (Elios, Art "tab") als eigene Reiter, ganz rechts.</summary>
    private List<TabViewModel> LoadModTabs(IServiceProvider services)
    {
        var paths = services.GetRequiredService<KiNexus.Core.Paths.AppPaths>();
        var scan = KiNexus.Core.Mods.ModLoader.Scan(System.IO.Path.Combine(paths.Root, KiNexus.Core.Mods.ModLoader.FolderName), AppInfo.Version);
        foreach (var problem in scan.Problems)
        {
            _logger.LogWarning("Erweiterung {Folder} nicht geladen: {Reason}", problem.Folder, problem.Reason);
        }

        foreach (var mod in scan.Mods)
        {
            _logger.LogInformation("Erweiterung geladen: {Id} {Version} ({Kind}, Rechte: {Permissions})", mod.Id, mod.Version, mod.Kind, string.Join(", ", mod.Permissions));
        }

        ModProblems = scan.Problems;
        var profile = System.IO.Path.Combine(paths.DataDirectory, "mods", "webview");
        return [.. scan.Mods.Select(mod => (TabViewModel)new ModTabViewModel(mod, profile, _engines, this))];
    }

    public ChatTabViewModel Chat { get; }

    public TrainingViewModel Training { get; }

    public VideoViewModel Video { get; }

    public MixerViewModel Mixer { get; }

    /// <summary>Knopf "Alternate Launch" (Open WebUI) in der Kopfleiste.</summary>
    public OpenWebUiViewModel OpenWebUi { get; }

    public IReadOnlyList<TabViewModel> Tabs { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChatTabSelected))]
    private TabViewModel _selectedTab;

    /// <summary>Der Stil-Umschalter ist nur im Chat-Tab sichtbar.</summary>
    public bool IsChatTabSelected => SelectedTab == Chat;

    // ----------------------------------------------------------- KI-Auswahl und Engine-Status

    public ObservableCollection<KiProfile> Kis { get; }

    [ObservableProperty] private KiProfile? _selectedKi;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PowerToolTip))]
    private EngineManagerState _engineState;
    [ObservableProperty] private string _engineStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UnloadCommand))]
    [NotifyPropertyChangedFor(nameof(PowerToolTip))]
    private bool _isModelLoaded;

    /// <summary>Power-Knopf: geladen = entladen, sonst die KI des Chats schon vorab laden (z.B. am Morgen).</summary>
    public string PowerToolTip => EngineState == EngineManagerState.Loading
        ? "Modell wird geladen …"
        : IsModelLoaded
            ? "Modell entladen: gibt VRAM und RAM sofort frei, z.B. vor dem Gamen"
            : $"Modell laden: {(Chat.Session.Ki ?? SelectedKi)?.DisplayName ?? "KI"} schon jetzt laden, damit die erste Antwort nicht warten muss";

    /// <summary>Klick auf den Power-Knopf: entladen, wenn ein Modell geladen ist, sonst vorab laden.</summary>
    [RelayCommand]
    private async Task TogglePowerAsync()
    {
        if (IsModelLoaded)
        {
            await UnloadAsync();
            return;
        }

        if (EngineState == EngineManagerState.Loading || (Chat.Session.Ki ?? SelectedKi) is not { } ki)
        {
            return;
        }

        try
        {
            await _engines.EnsureLoadedAsync(ki, null, _shutdown.Token);
        }
        catch (Exception ex) when (ex is InferenceException or OperationCanceledException or System.IO.IOException)
        {
            _logger.LogError(ex, "Vorab laden fehlgeschlagen.");
            EngineStatus = ex.Message;
        }
    }

    IReadOnlyList<KiProfile> IChatShell.Kis => Kis;

    partial void OnSelectedKiChanged(KiProfile? value)
    {
        Chat.Session.Ki = value;
        OnPropertyChanged(nameof(PowerToolTip));
    }

    public void SetStyle(ChatStyle style) => Chat.Style = style;

    public void OpenChatWith(KiProfile ki)
    {
        SelectedKi = Kis.FirstOrDefault(k => k.Id == ki.Id) ?? SelectedKi;
        SelectedTab = Chat;
        if (!Chat.Session.IsBusy)
        {
            Chat.Session.StartNewChat();
        }
    }

    public void OpenVideoWith(string modelPath)
    {
        SelectedTab = Video;
        _ = Video.SelectModelAsync(modelPath);
    }

    /// <summary>Liste neu aufbauen. Die gewählte KI bleibt gewählt, wenn es sie noch gibt.</summary>
    private void RefreshKis()
    {
        var selectedId = SelectedKi?.Id;
        var sorted = KiRegistry.SortForDisplay(_kis.All, _settings.Current.EngineOrder);
        Kis.Clear();
        foreach (var ki in sorted)
        {
            Kis.Add(ki);
        }

        SelectedKi = Kis.FirstOrDefault(k => k.Id == selectedId)
            ?? Kis.FirstOrDefault(k => k.Id == _settings.Current.DefaultKiId)
            ?? Kis.FirstOrDefault();
    }

    partial void OnSelectedTabChanged(TabViewModel value)
    {
        if (value is CreateHubViewModel hub)
        {
            _ = hub.RefreshPageAsync();
        }

        // Feineinstellungen und System-Prompt öffnen mit der KI aus der Kopfleiste.
        (value as KiEditorTabViewModel)?.Activate(SelectedKi);

        if (value is TrainingViewModel training)
        {
            _ = training.ActivateAsync();
        }

        if (value is VideoViewModel video)
        {
            _ = video.ActivateAsync();
        }
    }

    // ----------------------------------------------------------- Ressourcen

    [ObservableProperty] private string _vramText = "–";
    [ObservableProperty] private string _vramLabel = "VRAM";

    /// <summary>Kopfleiste: Grafikkarte, z.B. "RTX 5060 Laptop · 8 GB".</summary>
    [ObservableProperty] private string _gpuLabel = "";

    /// <summary>Hersteller der Hauptkarte (für die Farbe in der Kopfleiste).</summary>
    [ObservableProperty] private GpuVendor _gpuVendor = GpuVendor.Other;

    /// <summary>Tooltip der Kopfleiste: Grafikkarte, Treiber, Prozessor, RAM, llama.cpp-Build.</summary>
    [ObservableProperty] private string _hardwareText = "";
    [ObservableProperty] private string _ramText = "–";
    [ObservableProperty] private bool _isVramHigh;
    [ObservableProperty] private bool _isRamHigh;

    // ----------------------------------------------------------- Befehle

    [RelayCommand]
    private void OpenSettings() => _dialogs.ShowSettings();

    /// <summary>Für Strg + 1 bis 6. Der Parameter ist die Nummer des Tabs (1 = Chat).</summary>
    [RelayCommand]
    private void SelectTab(string number)
    {
        var index = int.Parse(number, CultureInfo.InvariantCulture) - 1;
        if (index >= 0 && index < Tabs.Count)
        {
            SelectedTab = Tabs[index];
        }
    }

    /// <summary>Knopf "Entladen": Gibt VRAM und RAM sofort frei, z.B. vor dem Gamen (Lektion 8). Auch die Sprache (ca. 2 GB RAM).</summary>
    [RelayCommand(CanExecute = nameof(IsModelLoaded))]
    public async Task UnloadAsync()
    {
        try
        {
            foreach (var module in Modules.AppModules.Loaded)
            {
                await module.UnloadAsync();
            }

            await Mixer.UnloadAsync();
            await _engines.UnloadAsync(CancellationToken.None);
        }
        catch (InferenceException ex)
        {
            _logger.LogError(ex, "Entladen fehlgeschlagen.");
            EngineStatus = ex.Message;
        }
    }

    /// <summary>Speichert Fenstergrösse, Lage und den offenen Tab.</summary>
    public async Task SaveWindowStateAsync(double left, double top, double width, double height, bool isMaximized, CancellationToken ct)
    {
        var settings = JsonDefaults.Clone(_settings.Current);
        settings.Window.Left = left;
        settings.Window.Top = top;
        settings.Window.Width = width;
        settings.Window.Height = height;
        settings.Window.IsMaximized = isMaximized;
        settings.Window.LastTab = SelectedTab.Id;

        await _settings.SaveAsync(settings, ct);
    }

    /// <summary>Beim Schliessen: Messung stoppen und das Modell entladen (gibt auch Ollamas VRAM frei).</summary>
    public async Task ShutdownAsync()
    {
        await _shutdown.CancelAsync();
        foreach (var module in Modules.AppModules.Loaded)
        {
            await module.ShutdownAsync();
        }

        await OpenWebUi.DisposeAsync();
        await Training.DisposeAsync();
        await Video.DisposeAsync();
        await Mixer.DisposeAsync();
        await _engines.DisposeAsync();
    }

    private void UpdateEngineState()
    {
        EngineState = _engines.State;
        EngineStatus = _engines.StatusMessage;
        IsModelLoaded = _engines.LoadedKi is not null;
    }

    /// <summary>Misst alle 2 Sekunden VRAM und RAM. Läuft, bis die App schliesst.</summary>
    private async Task RunResourceLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(ResourceInterval);
        try
        {
            var hardware = await Task.Run(() => _hardware.Current, ct);
            GpuLabel = hardware.GpuLabel;
            GpuVendor = hardware.PrimaryGpu?.Vendor ?? GpuVendor.Other;
            HardwareText = hardware.Describe() + Environment.NewLine + Environment.NewLine
                + "Belegt / gesamt, alle 2 Sekunden gemessen. Gelb ab 90 %.";
            do
            {
                var snapshot = await Task.Run(_resources.Read, ct);
                VramText = snapshot.VramText;
                VramLabel = snapshot.VramLabel;
                RamText = snapshot.RamText;
                IsVramHigh = snapshot.IsVramHigh;
                IsRamHigh = snapshot.IsRamHigh;
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
            // App wird geschlossen.
        }
    }
}
