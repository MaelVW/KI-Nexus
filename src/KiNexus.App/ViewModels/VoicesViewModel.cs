using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Paths;
using KiNexus.Core.Settings;
using KiNexus.Core.Voice;
using KiNexus.Engines.Voice;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>Eine Stimme in der Auswahl: Piper, Chatterbox (eingebaut) oder eine eigene.</summary>
/// <param name="Ref">Wie in <see cref="VoiceRefs"/>: Piper-Name, "chatterbox" oder "stimme:&lt;id&gt;".</param>
public sealed record VoiceOption(string Ref, string Name, string Kind)
{
    public bool IsChatterbox => VoiceRefs.IsChatterbox(Ref);

    public bool IsOwn => VoiceRefs.IsClone(Ref);

    public override string ToString() => Name;
}

/// <summary>Eine fertige Datei im Stimmen-Tab (data/stimmen/_ausgaben).</summary>
public sealed record VoiceOutput(string Path, string Name, string When);

/// <summary>
/// Der Stimmen-Tab (Bauplan Musik und Stimmen, S-2): Text sprechen lassen, eigene Stimmen anlegen (klonen) und verwalten,
/// einer KI eine Stimme geben. Eigene Stimmen und Chatterbox laufen über den Stimmen-Worker, Piper über einen kurzen eigenen Prozess.
/// </summary>
public sealed partial class VoicesViewModel : TabViewModel, IAsyncDisposable
{
    public const string SampleSentence = "Hallo! So klinge ich. Ich freue mich darauf, mit dir zu reden.";

    private readonly VoiceLibrary _library;
    private readonly StimmenWorker _chatterbox;
    private readonly ISettingsService _settings;
    private readonly AppPaths _paths;
    private readonly IKiRegistry _kis;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly EngineManager _engines;
    private readonly ILogger<VoicesViewModel> _logger;
    private readonly VoiceRecorder _recorder = new();
    private readonly MediaPlayer _player = new();
    private readonly System.Windows.Threading.DispatcherTimer _recordTimer;
    private CancellationTokenSource? _job;

    public VoicesViewModel(VoiceLibrary library, StimmenWorker chatterbox, ISettingsService settings, AppPaths paths, IKiRegistry kis,
        IDialogService dialogs, IShellService shell, EngineManager engines, ILogger<VoicesViewModel> logger)
        : base("stimmen", "Stimmen", Glyphs.Microphone)
    {
        _library = library;
        _chatterbox = chatterbox;
        _settings = settings;
        _paths = paths;
        _kis = kis;
        _dialogs = dialogs;
        _shell = shell;
        _engines = engines;
        _logger = logger;
        _onGpu = settings.Current.Voice.CloneDevice != ComputeDevice.Cpu;
        _recordTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _recordTimer.Tick += (_, _) =>
        {
            RecordText = string.Create(CultureInfo.InvariantCulture, $"Aufnahme läuft: {_recorder.Elapsed.TotalSeconds:0} s");
            if (_recorder.Elapsed.TotalSeconds >= 30)
            {
                StopRecording();
            }
        };
        _player.MediaEnded += (_, _) => PlayingPath = null;
        _recorder.Level += level => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => RecordLevel = Math.Max(level, RecordLevel * 0.8));
        kis.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.Invoke(RefreshKis);
        Refresh();
    }

    private StimmenInstallation Installation => StimmenInstallation.For(_paths, _paths.Resolve(_settings.Current.Paths.Models));

    private VoiceInstallation PiperInstallation => VoiceInstallation.For(_paths, _paths.Resolve(_settings.Current.Paths.Models));

    // ------------------------------------------------------------------ Zustand

    public ObservableCollection<VoiceOption> Voices { get; } = [];
    public ObservableCollection<ClonedVoice> OwnVoices { get; } = [];
    public ObservableCollection<VoiceOutput> Outputs { get; } = [];
    public ObservableCollection<KiProfile> Kis { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSetupProblem))]
    private string _setupProblem = "";

    public bool HasSetupProblem => SetupProblem.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = "";

    [ObservableProperty] private bool _statusIsError;

    public bool HasStatus => Status.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SpeakCommand), nameof(CreateVoiceCommand), nameof(CancelCommand))]
    private bool _isBusy;

    /// <summary>Chatterbox auf der Grafikkarte (schnell, ca. 4 GB VRAM) oder dem Prozessor (langsam).</summary>
    [ObservableProperty] private bool _onGpu;

    partial void OnOnGpuChanged(bool value)
    {
        var settings = JsonDefaults.Clone(_settings.Current);
        settings.Voice.CloneDevice = value ? ComputeDevice.Gpu : ComputeDevice.Cpu;
        _ = _settings.SaveAsync(settings, CancellationToken.None);
        _ = _chatterbox.StopAsync(); // Beim nächsten Gebrauch auf dem neuen Gerät starten.
    }

    // ------------------------------------------------------------------ Sprechen lassen

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SpeakCommand))]
    private string _text = SampleSentence;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsFeeling))]
    private VoiceOption? _selectedVoice;

    public bool ShowsFeeling => SelectedVoice?.IsChatterbox == true;

    /// <summary>Gefühl (Chatterbox): 0.25 ruhig bis 1.0 lebhaft.</summary>
    [ObservableProperty] private double _feeling = 0.5;

    /// <summary>Tempo (Chatterbox, CFG): klein = ruhiger.</summary>
    [ObservableProperty] private double _pace = 0.5;

    [ObservableProperty] private string? _playingPath;

    [RelayCommand(CanExecute = nameof(CanSpeak))]
    private async Task SpeakAsync()
    {
        if (SelectedVoice is not { } voice)
        {
            return;
        }

        await RunAsync("Spricht …", async ct =>
        {
            var output = _library.NewOutputFile(voice.Name);
            await SynthesizeAsync(voice, Text.Trim(), output, ct);
            RefreshOutputs();
            Play(output);
            ShowStatus($"Fertig: {Path.GetFileName(output)}");
        });
    }

    private bool CanSpeak() => !IsBusy && SelectedVoice is not null && Text.Trim().Length > 0;

    /// <summary>Text in eine Datei: Piper direkt, Chatterbox über den Stimmen-Worker (vorher Grafikspeicher prüfen).</summary>
    private async Task SynthesizeAsync(VoiceOption voice, string text, string output, CancellationToken ct)
    {
        if (!voice.IsChatterbox)
        {
            await PiperFileSynth.SynthesizeAsync(PiperInstallation, voice.Ref, text, output, null, ct);
            return;
        }

        if (!await EnsureChatterboxAsync(ct))
        {
            throw new OperationCanceledException(ct);
        }

        string? reference = null;
        var language = "de";
        if (voice.IsOwn && _library.Load(VoiceRefs.CloneId(voice.Ref)) is { } own)
        {
            reference = _library.ReferencePath(own);
            language = own.Language;
        }

        await _chatterbox.SynthesizeAsync(text, output, reference, language, Feeling, Pace, ct);
    }

    /// <summary>Chatterbox starten. Auf der Grafikkarte darf kein Chat-Modell mehr laden (ca. 4 GB VRAM), sonst wird es eng.</summary>
    private async Task<bool> EnsureChatterboxAsync(CancellationToken ct)
    {
        if (OnGpu && _engines.LoadedKi is { } loaded && !_chatterbox.IsRunning)
        {
            if (!_dialogs.Confirm("Chat-Modell entladen?", $"{loaded.DisplayName} belegt Grafikspeicher. Chatterbox braucht ca. 4 GB. Chat-Modell entladen?",
                    "Entladen und sprechen"))
            {
                return false;
            }

            await _engines.UnloadAsync(ct);
        }

        if (!_chatterbox.IsRunning)
        {
            Status = "Chatterbox wird geladen (ca. 10 Sekunden) …";
        }

        await _chatterbox.StartAsync(Installation, OnGpu ? "cuda" : "cpu", ct);
        return true;
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _job?.Cancel();

    // ------------------------------------------------------------------ Ausgaben

    [RelayCommand]
    private void Play(string path)
    {
        if (PlayingPath == path)
        {
            _player.Stop();
            PlayingPath = null;
            return;
        }

        _player.Open(new Uri(path));
        _player.Play();
        PlayingPath = path;
    }

    [RelayCommand]
    private void ShowInFolder(string path) => _shell.OpenFolder(Path.GetDirectoryName(path) ?? _library.OutputDirectory);

    [RelayCommand]
    private void DeleteOutput(string path)
    {
        if (PlayingPath == path)
        {
            _player.Close();
            PlayingPath = null;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            ShowStatus("Löschen ging nicht: " + ex.Message, error: true);
        }

        RefreshOutputs();
    }

    // ------------------------------------------------------------------ Stimme anlegen (klonen)

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateVoiceCommand))]
    private string _newName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateVoiceCommand))]
    [NotifyPropertyChangedFor(nameof(HasNewSource))]
    private string? _newSource;

    public bool HasNewSource => NewSource is not null;

    /// <summary>Pflicht: Es ist die eigene Stimme oder die Person hat zugestimmt.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateVoiceCommand))]
    private bool _consent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecording))]
    private string _recordText = "";

    [ObservableProperty] private double _recordLevel;

    public bool IsRecording => _recorder.IsRecording;

    public const string ReadAloudText =
        "Lies zum Aufnehmen zum Beispiel das hier vor: „Heute ist ein ruhiger Tag. Ich koche mir einen Tee, öffne das Fenster und höre den Vögeln zu. "
        + "Später rufe ich eine Freundin an und wir erzählen uns, was in der Woche alles passiert ist.“";

    [RelayCommand]
    private void PickSource()
    {
        if (_dialogs.PickAudioFile() is { } file)
        {
            NewSource = file;
            if (NewName.Length == 0)
            {
                NewName = Path.GetFileNameWithoutExtension(file);
            }
        }
    }

    [RelayCommand]
    private void ToggleRecording()
    {
        if (_recorder.IsRecording)
        {
            StopRecording();
            return;
        }

        try
        {
            var file = Path.Combine(_library.OutputDirectory, string.Create(CultureInfo.InvariantCulture, $"aufnahme_{DateTime.Now:yyyy-MM-dd_HHmmss}.wav"));
            _recorder.Start(file);
            _recordTimer.Start();
            RecordText = "Aufnahme läuft: 0 s";
        }
        catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException or IOException)
        {
            ShowStatus("Das Mikrofon ging nicht: " + ex.Message, error: true);
        }

        OnPropertyChanged(nameof(IsRecording));
    }

    private void StopRecording()
    {
        _recordTimer.Stop();
        var seconds = _recorder.Elapsed.TotalSeconds;
        if (_recorder.Stop() is { } file)
        {
            NewSource = file;
            RecordText = string.Create(CultureInfo.InvariantCulture, $"Aufgenommen: {seconds:0} Sekunden.");
            if (seconds < VoiceLibrary.MinSeconds)
            {
                ShowStatus(string.Create(CultureInfo.InvariantCulture, $"Die Aufnahme ist kurz ({seconds:0} s). Mit 10 bis 20 Sekunden klingt die Stimme genauer."), error: true);
            }
        }

        RecordLevel = 0;
        OnPropertyChanged(nameof(IsRecording));
    }

    [RelayCommand]
    private void PlaySource()
    {
        if (NewSource is { } source)
        {
            Play(source);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCreateVoice))]
    private async Task CreateVoiceAsync()
    {
        ClonedVoice voice;
        try
        {
            voice = _library.Create(NewName, NewSource!, Consent);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            ShowStatus(ex.Message, error: true);
            return;
        }

        NewName = "";
        NewSource = null;
        Consent = false;
        RecordText = "";
        Refresh();
        SelectedVoice = Voices.FirstOrDefault(v => v.Ref == VoiceRefs.ForClone(voice.Id));
        ShowStatus($"Stimme „{voice.Name}“ angelegt. Jetzt eine Hörprobe …");
        await PreviewAsync(voice);
    }

    private bool CanCreateVoice() => !IsBusy && Consent && NewSource is not null && NewName.Trim().Length > 0;

    // ------------------------------------------------------------------ Stimmen verwalten

    [RelayCommand]
    private Task PreviewAsync(ClonedVoice voice) => RunAsync($"Hörprobe von {voice.Name} …", async ct =>
    {
        var output = _library.NewOutputFile(voice.Name);
        await SynthesizeAsync(new VoiceOption(VoiceRefs.ForClone(voice.Id), voice.Name, "eigene"), SampleSentence, output, ct);
        RefreshOutputs();
        Play(output);
        ShowStatus($"Hörprobe von {voice.Name}.");
    });

    [RelayCommand]
    private void PlayReference(ClonedVoice voice) => Play(_library.ReferencePath(voice));

    [RelayCommand]
    private void DeleteVoice(ClonedVoice voice)
    {
        if (!_dialogs.Confirm("Stimme löschen", $"„{voice.Name}“ und ihre Aufnahme löschen? KIs mit dieser Stimme sprechen danach mit der Standardstimme.", "Löschen"))
        {
            return;
        }

        _player.Close();
        PlayingPath = null;
        _library.Delete(voice.Id);
        Refresh();
    }

    [ObservableProperty] private KiProfile? _assignKi;

    /// <summary>Die gewählte Stimme der gewählten KI geben (Gespräch-Stil, Fun-Tab, Tool sprechen).</summary>
    [RelayCommand]
    private async Task AssignAsync()
    {
        if (AssignKi is not { } ki || SelectedVoice is not { } voice)
        {
            ShowStatus("Wähle oben eine Stimme und hier eine KI.", error: true);
            return;
        }

        var updated = JsonDefaults.Clone(ki);
        updated.Voice.Voice = voice.Ref;
        await _kis.SaveAsync(updated, CancellationToken.None);
        ShowStatus($"{ki.DisplayName} spricht jetzt mit „{voice.Name}“.");
    }

    // ------------------------------------------------------------------ Hilfen

    private async Task RunAsync(string what, Func<CancellationToken, Task> work)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        using var cts = new CancellationTokenSource();
        _job = cts;
        ShowStatus(what);
        try
        {
            await work(cts.Token);
        }
        catch (OperationCanceledException)
        {
            ShowStatus("Abgebrochen.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Stimmen-Tab: {What} fehlgeschlagen.", what);
            ShowStatus(ex.Message, error: true);
        }
        finally
        {
            _job = null;
            IsBusy = false;
        }
    }

    private void ShowStatus(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }

    [RelayCommand]
    private void Refresh()
    {
        SetupProblem = Installation.Problem() ?? "";
        var selected = SelectedVoice?.Ref;
        Voices.Clear();
        OwnVoices.Clear();
        foreach (var own in _library.List())
        {
            OwnVoices.Add(own);
            Voices.Add(new VoiceOption(VoiceRefs.ForClone(own.Id), $"{own.Name} (eigene Stimme)", "eigene"));
        }

        Voices.Add(new VoiceOption(VoiceRefs.ChatterboxDefault, "Chatterbox (eingebaut)", "chatterbox"));
        foreach (var piper in PiperInstallation.Voices())
        {
            Voices.Add(new VoiceOption(piper, VoiceInstallation.DisplayName(piper) + " · Piper", "piper"));
        }

        SelectedVoice = Voices.FirstOrDefault(v => v.Ref == selected) ?? Voices.FirstOrDefault();
        RefreshOutputs();
        RefreshKis();
    }

    private void RefreshKis()
    {
        var selected = AssignKi?.Id;
        Kis.Clear();
        foreach (var ki in _kis.All.OrderBy(k => k.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            Kis.Add(ki);
        }

        AssignKi = Kis.FirstOrDefault(k => k.Id == selected);
    }

    private void RefreshOutputs()
    {
        Outputs.Clear();
        if (!Directory.Exists(_library.OutputDirectory))
        {
            return;
        }

        foreach (var file in new DirectoryInfo(_library.OutputDirectory).EnumerateFiles("*.wav").OrderByDescending(f => f.LastWriteTime).Take(30))
        {
            Outputs.Add(new VoiceOutput(file.FullName, file.Name, file.LastWriteTime.ToString("d.M. HH:mm", CultureInfo.GetCultureInfo("de-CH"))));
        }
    }

    /// <summary>Knopf „Entladen“: Chatterbox beenden (gibt VRAM frei).</summary>
    public Task UnloadAsync() => _chatterbox.StopAsync();

    public async ValueTask DisposeAsync()
    {
        _recorder.Dispose();
        _player.Close();
        await _chatterbox.DisposeAsync();
    }
}
