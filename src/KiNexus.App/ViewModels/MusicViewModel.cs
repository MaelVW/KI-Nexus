using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core.Inference;
using KiNexus.Core.Paths;
using KiNexus.Core.Settings;
using KiNexus.Core.Video;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>
/// Mixer → Musik (Bauplan Musik und Stimmen, M-2): Stil, Liedtext (auch von der Kopf-KI geschrieben), Länge, Tempo, Tonart.
/// Erzeugt mit ACE-Step 1.5 über das ComfyUI des Studios, die Stücke landen in data/musik.
/// </summary>
public sealed partial class MusicViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IVideoBackend _backend;
    private readonly EngineManager _engines;
    private readonly MusicLibrary _library;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly ILogger<MusicViewModel> _logger;
    private readonly MediaPlayer _player = new();
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private readonly System.Windows.Threading.DispatcherTimer _timer;
    private CancellationTokenSource? _job;

    private readonly AppPaths _paths;
    private readonly ISettingsService _settings;

    public MusicViewModel(IVideoBackend backend, EngineManager engines, MusicLibrary library, IDialogService dialogs, IShellService shell,
        AppPaths paths, ISettingsService settings, ILogger<MusicViewModel> logger)
    {
        _paths = paths;
        _settings = settings;
        _backend = backend;
        _engines = engines;
        _library = library;
        _dialogs = dialogs;
        _shell = shell;
        _logger = logger;
        _player.MediaEnded += (_, _) => PlayingPath = null;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => ElapsedText = string.Create(CultureInfo.InvariantCulture, $"{_clock.Elapsed.TotalSeconds:0} s");
        Refresh();
    }

    /// <summary>Die KI aus der Kopfleiste (schreibt Liedtexte). Setzt das Hauptfenster.</summary>
    public IChatShell? Shell { get; set; }

    private string MusicDirectory => Path.Combine(_paths.Resolve(_settings.Current.Paths.Models), "music");

    /// <summary>Gewähltes Modell und LoRA (von Hugging Face geladene stehen hier auch).</summary>
    public MusicModelSet Models => MusicModelSet.AceStep15Turbo with
    {
        Name = SelectedModel is { } model && model != MusicModelSet.AceStep15Turbo.Model ? Path.GetFileNameWithoutExtension(model) : MusicModelSet.AceStep15Turbo.Name,
        Model = SelectedModel ?? MusicModelSet.AceStep15Turbo.Model,
        Lora = SelectedLora is { Length: > 0 } lora && lora != NoLora ? lora : null,
        LoraStrength = LoraStrength,
    };

    public const string NoLora = "(ohne LoRA)";

    public ObservableCollection<string> ModelChoices { get; } = [];

    public ObservableCollection<string> LoraChoices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetupProblem), nameof(HasSetupProblem))]
    private string? _selectedModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLora))]
    private string? _selectedLora = NoLora;

    public bool HasLora => SelectedLora is { Length: > 0 } lora && lora != NoLora;

    [ObservableProperty] private double _loraStrength = 1.0;

    public ObservableCollection<MusicEntry> Songs { get; } = [];

    public IReadOnlyList<string> KeyScales => MusicRequest.KeyScales;

    public IReadOnlyList<LanguageChoice> Languages { get; } = [.. MusicRequest.Languages.Select(l => new LanguageChoice(l.Code, l.Name))];

    public IReadOnlyList<int> Lengths { get; } = [30, 45, 60, 90, 120, 180, 240];

    // ------------------------------------------------------------------ Eingaben

    [ObservableProperty] private string _idea = "";
    [ObservableProperty] private string _title = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GenerateCommand))]
    private string _tags = "pop, female vocals, acoustic guitar, piano, warm, uplifting";

    [ObservableProperty] private string _lyrics = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLyrics))]
    private bool _instrumental;

    public bool ShowsLyrics => !Instrumental;

    [ObservableProperty] private int _seconds = 60;
    [ObservableProperty] private int _bpm = 110;
    [ObservableProperty] private string _keyScale = "C major";
    [ObservableProperty] private LanguageChoice? _language;

    /// <summary>Leer = zufällig.</summary>
    [ObservableProperty] private string _seed = "";

    // ------------------------------------------------------------------ Zustand

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GenerateCommand), nameof(WriteLyricsCommand), nameof(CancelCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private string _elapsedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = "";

    [ObservableProperty] private bool _statusIsError;
    [ObservableProperty] private string? _playingPath;

    public bool HasStatus => Status.Length > 0;

    public string? SetupProblem => _backend.SetupProblem(Models);

    public bool HasSetupProblem => SetupProblem is not null;

    // ------------------------------------------------------------------ Liedtext schreiben lassen

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task WriteLyricsAsync()
    {
        if (Shell?.SelectedKi is not { } ki)
        {
            ShowStatus("Wähle oben in der Kopfleiste eine KI. Sie schreibt dann Stil und Liedtext.", error: true);
            return;
        }

        var idea = Idea.Trim().Length > 0 ? Idea.Trim() : Title.Trim();
        if (idea.Length == 0)
        {
            ShowStatus("Schreib zuerst kurz deine Idee (z.B. „Sommerlied über einen Roadtrip mit Freunden“).", error: true);
            return;
        }

        var loadedBefore = _engines.LoadedKi is not null;
        IsBusy = true;
        StageText = $"{ki.DisplayName} schreibt das Lied …";
        var answer = new System.Text.StringBuilder();
        try
        {
            var messages = MusicLyricsWriter.Messages(idea, Language?.Name ?? "Deutsch", Seconds, Instrumental);
            await foreach (var chunk in _engines.StreamAsync(new ChatRequest(ki, messages, Think: false, MaxTokens: 900), null, CancellationToken.None))
            {
                answer.Append(chunk.Text);
            }

            var (title, tags, bpm, key, lyrics) = MusicLyricsWriter.Parse(answer.ToString());
            if (tags.Length == 0 && lyrics.Length == 0)
            {
                ShowStatus($"{ki.DisplayName} hat kein brauchbares Lied geliefert. Versuch es nochmals oder mit einer anderen KI.", error: true);
                return;
            }

            Title = title.Length > 0 ? title : Title;
            Tags = tags.Length > 0 ? tags : Tags;
            Bpm = bpm > 0 ? bpm : Bpm;
            KeyScale = key.Length > 0 ? key : KeyScale;
            if (!Instrumental && lyrics.Length > 0)
            {
                Lyrics = lyrics;
            }

            ShowStatus($"{ki.DisplayName} hat Stil und Text geschrieben. Ändern geht direkt in den Feldern.");
        }
        catch (Exception ex) when (ex is InferenceException or HttpRequestException or IOException)
        {
            _logger.LogWarning(ex, "Liedtext schreiben fehlgeschlagen.");
            ShowStatus("Das hat nicht geklappt: " + ex.Message, error: true);
        }
        finally
        {
            // Musik braucht den Grafikspeicher. Hat erst das Schreiben die KI geladen, gleich wieder entladen.
            if (!loadedBefore)
            {
                await _engines.UnloadAsync(CancellationToken.None);
            }

            StageText = "";
            IsBusy = false;
        }
    }

    // ------------------------------------------------------------------ Erzeugen

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task GenerateAsync()
    {
        var seed = long.TryParse(Seed.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var given) && given >= 0 ? given : Random.Shared.Next(1, int.MaxValue);
        var request = new MusicRequest(Tags, Instrumental ? MusicRequest.InstrumentalLyrics : Lyrics, Seconds, Bpm, KeyScale, "4", Language?.Code ?? "de", seed);
        if (request.Problem() is { } problem)
        {
            ShowStatus(problem, error: true);
            return;
        }

        if (_backend.State == VideoBackendState.Busy)
        {
            ShowStatus("Das Studio rechnet gerade (Bild oder Video). Versuch es, wenn der Auftrag fertig ist.", error: true);
            return;
        }

        if (_engines.LoadedKi is { } loaded)
        {
            if (!_dialogs.Confirm("Chat-Modell entladen", $"{loaded.DisplayName} belegt Grafikspeicher. Für die Musik wird es entladen.", "Entladen und starten"))
            {
                return;
            }

            await _engines.UnloadAsync(CancellationToken.None);
        }

        IsBusy = true;
        ShowStatus("");
        StageText = "Startet …";
        _clock.Restart();
        _timer.Start();
        using var job = new CancellationTokenSource();
        _job = job;
        using var block = _engines.Block("Gerade entsteht Musik. Chatten geht wieder, wenn sie fertig ist.");
        try
        {
            await foreach (var progress in _backend.GenerateMusicAsync(request, Models, job.Token))
            {
                switch (progress)
                {
                    case VideoStage stage:
                        StageText = stage.Text;
                        break;
                    case VideoStep step:
                        StageText = string.Create(CultureInfo.InvariantCulture, $"Musik erzeugen: Schritt {step.Step} von {step.TotalSteps}");
                        break;
                    case MusicDone done:
                        var entry = _library.Add(done, request, Models, Title.Trim().Length > 0 ? Title : Tags.Split(',')[0]);
                        Refresh();
                        Play(entry.AudioPath);
                        ShowStatus(string.Create(CultureInfo.InvariantCulture, $"Fertig in {_clock.Elapsed.TotalSeconds:0} s: {entry.Title} (Seed {seed})."));
                        break;
                    case VideoFailed failed:
                        ShowStatus(failed.Message, error: true);
                        break;
                    case VideoCancelled:
                        ShowStatus("Abgebrochen.");
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Musik fehlgeschlagen.");
            ShowStatus("Die Musik ist fehlgeschlagen: " + ex.Message, error: true);
        }
        finally
        {
            _timer.Stop();
            _job = null;
            StageText = "";
            IsBusy = false;
            try
            {
                await _backend.FreeMemoryAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                _logger.LogDebug(ex, "Speicher freigeben nach der Musik hat nicht geklappt.");
            }
        }
    }

    private bool CanWork() => !IsBusy;

    private bool CanGenerate() => !IsBusy && Tags.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _job?.Cancel();

    // ------------------------------------------------------------------ Bibliothek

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

    /// <summary>Stil, Text und Einstellungen eines Stücks übernehmen (für eine neue Fassung).</summary>
    [RelayCommand]
    private void Reuse(MusicEntry entry)
    {
        Title = entry.Title;
        Tags = entry.Tags;
        Instrumental = entry.IsInstrumental;
        Lyrics = entry.IsInstrumental ? "" : entry.Lyrics;
        Seconds = (int)Math.Round(entry.Seconds);
        Bpm = entry.Bpm > 0 ? entry.Bpm : Bpm;
        KeyScale = KeyScales.Contains(entry.KeyScale) ? entry.KeyScale : KeyScale;
        Language = Languages.FirstOrDefault(l => l.Code == entry.Language) ?? Language;
        Seed = entry.Seed.ToString(CultureInfo.InvariantCulture);
        ShowStatus("Übernommen. Gleicher Seed = gleiches Stück; Seed leeren für eine neue Fassung.");
    }

    [RelayCommand]
    private void ShowInFolder() => _shell.OpenFolder(_library.Directory);

    [RelayCommand]
    private void Delete(MusicEntry entry)
    {
        if (!_dialogs.Confirm("Stück löschen", $"„{entry.Title}“ löschen?", "Löschen"))
        {
            return;
        }

        if (PlayingPath == entry.AudioPath)
        {
            _player.Close();
            PlayingPath = null;
        }

        _library.Delete(entry);
        Refresh();
    }

    [RelayCommand]
    public void Refresh()
    {
        Directory.CreateDirectory(_library.Directory);
        Songs.Clear();
        foreach (var song in _library.List())
        {
            Songs.Add(song);
        }

        Language ??= Languages[0];
        var model = SelectedModel;
        var loraChoice = SelectedLora;
        ModelChoices.Clear();
        foreach (var file in MusicModelSet.FindModels(MusicDirectory))
        {
            ModelChoices.Add(file);
        }

        LoraChoices.Clear();
        LoraChoices.Add(NoLora);
        foreach (var file in MusicModelSet.FindLoras(MusicDirectory))
        {
            LoraChoices.Add(file);
        }

        SelectedModel = model is not null && ModelChoices.Contains(model) ? model : ModelChoices.FirstOrDefault();
        SelectedLora = loraChoice is not null && LoraChoices.Contains(loraChoice) ? loraChoice : NoLora;
        OnPropertyChanged(nameof(SetupProblem));
        OnPropertyChanged(nameof(HasSetupProblem));
    }

    private void ShowStatus(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }

    public ValueTask DisposeAsync()
    {
        _player.Close();
        return ValueTask.CompletedTask;
    }
}

public sealed record LanguageChoice(string Code, string Name)
{
    public override string ToString() => Name;
}
