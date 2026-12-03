using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core.Inference;
using KiNexus.Core.Protocols;
using KiNexus.Engines;
using KiNexus.Engines.Voice;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>Ein Sprecher zum Umbenennen: alter Name (z.B. „Sprecher 1“) und neuer Name.</summary>
public sealed partial class SpeakerNameViewModel(string current) : ObservableObject
{
    public string Current { get; } = current;

    [ObservableProperty]
    private string _newName = current;
}

/// <summary>
/// Mixer → Protokoll (Bauplan N4, Teil 2): aufnehmen oder Datei wählen, Protokoll schreiben lassen (Transkript mit Sprechern,
/// Zusammenfassung durch die KI aus der Kopfleiste), gespeicherte Protokolle ansehen, Sprecher umbenennen, kopieren.
/// </summary>
public sealed partial class ProtocolViewModel : ObservableObject, IAsyncDisposable
{
    private readonly ProtocolMaker _maker;
    private readonly ProtocolStore _store;
    private readonly EngineManager _engines;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;
    private readonly ILogger<ProtocolViewModel> _logger;
    private readonly VoiceRecorder _recorder = new();
    private readonly System.Windows.Threading.DispatcherTimer _recordTimer;
    private CancellationTokenSource? _cancel;

    public ProtocolViewModel(ProtocolMaker maker, ProtocolStore store, EngineManager engines, IDialogService dialogs, IShellService shell,
        ILogger<ProtocolViewModel> logger)
    {
        _maker = maker;
        _store = store;
        _engines = engines;
        _dialogs = dialogs;
        _shell = shell;
        _logger = logger;
        _recordTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _recordTimer.Tick += (_, _) => RecordText = (_recorder.IsPaused ? "Pausiert: " : "Aufnahme läuft: ") + ProtocolTranscript.Time(_recorder.Elapsed.TotalSeconds);
        _recorder.Level += level => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => RecordLevel = Math.Max(level, RecordLevel * 0.8));
    }

    /// <summary>Die KI aus der Kopfleiste schreibt das Protokoll.</summary>
    public IChatShell? Shell { get; set; }

    public ObservableCollection<ProtocolEntry> Entries { get; } = [];

    public ObservableCollection<SpeakerNameViewModel> Speakers { get; } = [];

    [ObservableProperty]
    private string _title = "";

    /// <summary>Anzahl Sprecher als Text; leer = automatisch erkennen.</summary>
    [ObservableProperty]
    private string _speakerCount = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWork))]
    [NotifyCanExecuteChangedFor(nameof(PickFileCommand), nameof(ToggleRecordingCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _stageText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = "";

    [ObservableProperty]
    private bool _isError;

    [ObservableProperty]
    private string _recordText = "";

    [ObservableProperty]
    private double _recordLevel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedText))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand), nameof(OpenFolderCommand), nameof(RenameSpeakersCommand))]
    private ProtocolEntry? _selectedEntry;

    public bool CanWork => !IsBusy;

    public bool HasStatus => Status.Length > 0;

    public bool HasSelection => SelectedEntry is not null;

    public bool HasNoEntries => Entries.Count == 0;

    public bool IsRecording => _recorder.IsRecording;

    public bool IsPaused => _recorder.IsPaused;

    public string RecordButtonText => IsRecording ? "Stopp und Protokoll schreiben" : "Aufnahme starten";

    public string PauseButtonText => IsPaused ? "Weiter" : "Pause";

    public string? SetupProblem => _maker.Problem();

    public bool HasSetupProblem => SetupProblem is not null;

    /// <summary>Das gewählte Protokoll und darunter das Transkript.</summary>
    public string SelectedText => SelectedEntry is { } entry
        ? ProtocolStore.ToMarkdown(entry) + "\n---\n\n" + ProtocolTranscript.ToMarkdown(entry.Sections)
        : "";

    partial void OnSelectedEntryChanged(ProtocolEntry? value)
    {
        Speakers.Clear();
        foreach (var speaker in value?.Speakers ?? [])
        {
            Speakers.Add(new SpeakerNameViewModel(speaker));
        }
    }

    [RelayCommand]
    public void Refresh()
    {
        var selected = SelectedEntry?.Name;
        Entries.Clear();
        foreach (var entry in _store.List())
        {
            Entries.Add(entry);
        }

        SelectedEntry = Entries.FirstOrDefault(e => e.Name == selected) ?? Entries.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoEntries));
        OnPropertyChanged(nameof(SetupProblem));
        OnPropertyChanged(nameof(HasSetupProblem));
    }

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task PickFileAsync()
    {
        if (_dialogs.PickRecording() is { } file)
        {
            await CreateAsync(file, deleteAfter: false);
        }
    }

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task ToggleRecordingAsync()
    {
        if (_recorder.IsRecording)
        {
            _recordTimer.Stop();
            var seconds = _recorder.Elapsed.TotalSeconds;
            var file = _recorder.Stop();
            RecordLevel = 0;
            NotifyRecording();
            RecordText = "Aufgenommen: " + ProtocolTranscript.Time(seconds);
            if (file is not null && seconds >= 2)
            {
                await CreateAsync(file, deleteAfter: true);
            }

            return;
        }

        try
        {
            var file = Path.Combine(_store.Root, "_aufnahmen", $"aufnahme-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.wav");
            _recorder.Start(file);
            _recordTimer.Start();
            RecordText = "Aufnahme läuft: 0:00";
            ShowStatus("");
        }
        catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException or IOException)
        {
            ShowStatus("Das Mikrofon lässt sich nicht öffnen: " + ex.Message, error: true);
        }

        NotifyRecording();
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (_recorder.IsPaused)
        {
            _recorder.Resume();
        }
        else
        {
            _recorder.Pause();
        }

        NotifyRecording();
    }

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    private async Task CreateAsync(string file, bool deleteAfter)
    {
        if (Shell?.SelectedKi is not { } ki)
        {
            ShowStatus("Wähle oben in der Kopfleiste eine KI. Sie schreibt dann das Protokoll.", error: true);
            return;
        }

        var speakers = int.TryParse(SpeakerCount.Trim(), out var count) && count is > 0 and < 20 ? count : -1;
        IsBusy = true;
        ShowStatus("");
        StageText = "Transkript wird vorbereitet …";
        _cancel = new CancellationTokenSource();
        var progress = new Progress<string>(text => StageText = text);
        try
        {
            var entry = await _maker.CreateAsync(file, Title, ki, speakers, async (request, token) =>
            {
                var answer = new System.Text.StringBuilder();
                await foreach (var chunk in _engines.StreamAsync(request, null, token))
                {
                    answer.Append(chunk.Text);
                }

                return answer.ToString();
            }, progress, _cancel.Token);

            if (deleteAfter)
            {
                TryDelete(file);
            }

            Title = "";
            Refresh();
            SelectedEntry = Entries.FirstOrDefault(e => e.Name == entry.Name);
            ShowStatus($"Protokoll gespeichert: {entry.Name}" + (entry.Note is { } note ? $". {note}" : ""));
        }
        catch (OperationCanceledException)
        {
            ShowStatus("Abgebrochen." + (deleteAfter ? $" Die Aufnahme liegt noch in {file}." : ""));
        }
        catch (Exception ex) when (ex is InvalidOperationException or InferenceException or System.Net.Http.HttpRequestException or IOException
                                       or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Protokoll fehlgeschlagen.");
            ShowStatus("Das Protokoll hat nicht geklappt: " + ex.Message + (deleteAfter ? $" Die Aufnahme liegt in {file}." : ""), error: true);
        }
        finally
        {
            _cancel.Dispose();
            _cancel = null;
            StageText = "";
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void RenameSpeakers()
    {
        if (SelectedEntry is not { } entry)
        {
            return;
        }

        var names = Speakers.Where(s => s.NewName.Trim().Length > 0 && s.NewName.Trim() != s.Current)
            .ToDictionary(s => s.Current, s => s.NewName.Trim());
        if (names.Count == 0)
        {
            return;
        }

        var renamed = _store.RenameSpeakers(entry, names);
        Refresh();
        SelectedEntry = Entries.FirstOrDefault(e => e.Name == renamed.Name);
        ShowStatus("Sprecher umbenannt.");
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Copy()
    {
        if (SelectedEntry is { } entry)
        {
            System.Windows.Clipboard.SetText(ProtocolStore.ToMarkdown(entry));
            ShowStatus("Protokoll kopiert (Markdown).");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void OpenFolder()
    {
        if (SelectedEntry is { } entry)
        {
            _shell.OpenFolder(entry.Folder);
        }
    }

    private void NotifyRecording()
    {
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(RecordButtonText));
        OnPropertyChanged(nameof(PauseButtonText));
    }

    private void ShowStatus(string text, bool error = false)
    {
        Status = text;
        IsError = error;
    }

    private void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException ex)
        {
            _logger.LogInformation(ex, "Aufnahme {File} liess sich nicht löschen.", file);
        }
    }

    public ValueTask DisposeAsync()
    {
        _recordTimer.Stop();
        _recorder.Dispose();
        _cancel?.Cancel();
        return ValueTask.CompletedTask;
    }
}
