using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core.Inference;
using KiNexus.Core.Kis;
using KiNexus.Core.Knowledge;
using KiNexus.Core.Settings;
using KiNexus.Core.Training;
using KiNexus.Engines;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>Ein erzeugtes Beispiel in der Vorschau: behalten (Häkchen), ändern (Textfelder) oder verwerfen.</summary>
public sealed partial class GeneratedExampleViewModel(TrainingExample example) : ObservableObject
{
    [ObservableProperty]
    private bool _keep = true;

    [ObservableProperty]
    private string _question = example.Question;

    [ObservableProperty]
    private string _answer = example.Answer;

    public string? System { get; } = example.System;

    public TrainingExample ToExample() => new(Question.Trim(), Answer.Trim(), System);
}

/// <summary>Eine Quelle zur Auswahl.</summary>
public sealed record TrainingSourceChoice(TrainingSource Source, string Name, string Hint);

/// <summary>
/// Training → „Mit KI erzeugen“ (Bauplan N6): Eine KI schreibt Beispiele aus einer Beschreibung, aus Unterlagen oder verbessert
/// bestehende. Alles kommt zuerst in die Vorschau; erst „Übernehmen“ schreibt in den Datensatz.
/// </summary>
public sealed partial class TrainingGeneratorViewModel : ObservableObject
{
    private readonly IKiRegistry _kis;
    private readonly EngineManager _engines;
    private readonly IDialogService _dialogs;
    private readonly ISettingsService _settings;
    private readonly ILogger _logger;
    private readonly Func<IReadOnlyList<TrainingExample>> _existing;
    private readonly Func<IReadOnlyList<TrainingExample>, int> _add;
    private CancellationTokenSource? _cancel;

    public TrainingGeneratorViewModel(IKiRegistry kis, EngineManager engines, IDialogService dialogs, ISettingsService settings, ILogger logger,
        Func<IReadOnlyList<TrainingExample>> existing, Func<IReadOnlyList<TrainingExample>, int> add)
    {
        _kis = kis;
        _engines = engines;
        _dialogs = dialogs;
        _settings = settings;
        _logger = logger;
        _existing = existing;
        _add = add;
        _source = Sources[0];
    }

    public IReadOnlyList<TrainingSourceChoice> Sources { get; } =
    [
        new(TrainingSource.Description, "Beschreibung", "Wie die neue KI sein soll, z.B. „Sie heisst Nexi, antwortet freundlich auf Schweizerdeutsch und endet mit ‚Gruss, Nexi.‘“"),
        new(TrainingSource.Text, "Unterlagen", "Text einfügen oder eine Datei laden (PDF, Word, Text, z.B. aus einem Wissensordner). Daraus werden Fragen und Antworten."),
        new(TrainingSource.Improve, "Bestehende verbessern", "Die Beispiele im Datensatz klarer schreiben und die Fragen anders formulieren (mehr Abwechslung). Optional ein Wunsch unten."),
    ];

    public ObservableCollection<KiProfile> Writers { get; } = [];

    public ObservableCollection<GeneratedExampleViewModel> Preview { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsText), nameof(DescriptionLabel))]
    private TrainingSourceChoice _source;

    [ObservableProperty]
    private KiProfile? _writer;

    [ObservableProperty]
    private string _description = "";

    [ObservableProperty]
    private string _sourceText = "";

    [ObservableProperty]
    private string _count = "20";

    [ObservableProperty]
    private string _style = "Deutsch, natürlich";

    [ObservableProperty]
    private string _systemPrompt = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWork))]
    [NotifyCanExecuteChangedFor(nameof(GenerateCommand), nameof(LoadFileCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _progressText = "";

    [ObservableProperty]
    private string _status = "";

    public bool CanWork => !IsBusy;

    public bool IsText => Source.Source == TrainingSource.Text;

    public bool HasPreview => Preview.Count > 0;

    public string DescriptionLabel => Source.Source switch
    {
        TrainingSource.Description => "Beschreibung der neuen KI",
        TrainingSource.Text => "Zusätzlicher Wunsch (optional)",
        _ => "Wunsch (optional)",
    };

    [RelayCommand]
    private void Toggle()
    {
        IsOpen = !IsOpen;
        if (IsOpen)
        {
            var saved = _settings.Current.Training;
            var selected = Writer?.Id ?? saved.GeneratorKiId;
            if (Writer is null)
            {
                Count = Math.Clamp(saved.GeneratorCount, TrainingDataGenerator.MinCount, TrainingDataGenerator.MaxCount).ToString(System.Globalization.CultureInfo.InvariantCulture);
                Style = string.IsNullOrWhiteSpace(saved.GeneratorStyle) ? Style : saved.GeneratorStyle;
            }

            Writers.Clear();
            foreach (var ki in _kis.All)
            {
                Writers.Add(ki);
            }

            // Standard: die geladene KI (grössere KIs schreiben bessere Beispiele), sonst die erste.
            Writer = Writers.FirstOrDefault(k => k.Id == selected) ?? Writers.FirstOrDefault(k => k.Id == _engines.LoadedKi?.Id) ?? Writers.FirstOrDefault();
        }
    }

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task LoadFileAsync()
    {
        if (_dialogs.PickTextDocument() is not { } file)
        {
            return;
        }

        try
        {
            var pages = await KnowledgeText.ReadAsync(file, CancellationToken.None);
            SourceText = string.Join("\n\n", pages.Select(p => p.Text.Trim()).Where(t => t.Length > 0));
            Status = SourceText.Length == 0 ? "In der Datei ist kein lesbarer Text (bei einem Scan: zuerst Texterkennung)." : $"{Path.GetFileName(file)} geladen ({SourceText.Length:N0} Zeichen).";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "Die Datei liess sich nicht lesen: " + ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task GenerateAsync()
    {
        if (Writer is not { } ki)
        {
            Status = "Wähle die KI, die die Beispiele schreibt.";
            return;
        }

        var count = int.TryParse(Count.Trim(), out var n) ? Math.Clamp(n, TrainingDataGenerator.MinCount, TrainingDataGenerator.MaxCount) : 20;
        var existing = _existing();
        var request = new TrainingGeneratorRequest(Source.Source, Description, TrainingDataGenerator.SplitText(SourceText), existing, count, Style,
            string.IsNullOrWhiteSpace(SystemPrompt) ? null : SystemPrompt);
        var problem = Source.Source switch
        {
            TrainingSource.Description when Description.Trim().Length == 0 => "Schreib zuerst die Beschreibung der neuen KI.",
            TrainingSource.Text when request.TextParts.Count == 0 => "Füge zuerst Unterlagen ein oder lade eine Datei.",
            TrainingSource.Improve when existing.Count == 0 => "Im Datensatz sind noch keine Beispiele zum Verbessern.",
            _ => null,
        };
        if (problem is not null)
        {
            Status = problem;
            return;
        }

        _ = RememberAsync(ki, count);
        IsBusy = true;
        Status = "";
        _cancel = new CancellationTokenSource();
        var notes = new List<string>();
        var progress = new Progress<TrainingGeneratorProgress>(p =>
        {
            ProgressText = $"Teil {p.Part} von {p.Parts}: {p.Kept} Beispiele" + (p.Duplicates + p.Empty > 0 ? $" ({p.Duplicates} doppelt, {p.Empty} leer verworfen)" : "");
            if (p.Error is not null)
            {
                notes.Add($"Teil {p.Part} übersprungen: {p.Error}");
            }
        });
        try
        {
            ProgressText = $"{ki.DisplayName} schreibt …";
            var examples = await TrainingDataGenerator.GenerateAsync(request, ki, async (chatRequest, token) =>
            {
                var answer = new System.Text.StringBuilder();
                await foreach (var chunk in _engines.StreamAsync(chatRequest, null, token))
                {
                    answer.Append(chunk.Text);
                }

                return answer.ToString();
            }, progress, _cancel.Token);

            foreach (var example in examples)
            {
                Preview.Add(new GeneratedExampleViewModel(example));
            }

            Status = $"{examples.Count} Beispiele in der Vorschau. Prüfen, ändern, dann übernehmen." + (notes.Count > 0 ? " " + string.Join(" ", notes) : "");
        }
        catch (OperationCanceledException)
        {
            Status = "Abgebrochen.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Net.Http.HttpRequestException)
        {
            _logger.LogWarning(ex, "Trainingsbeispiele erzeugen fehlgeschlagen.");
            Status = "Das hat nicht geklappt: " + ex.Message;
        }
        finally
        {
            _cancel.Dispose();
            _cancel = null;
            ProgressText = "";
            IsBusy = false;
            OnPropertyChanged(nameof(HasPreview));
        }
    }

    /// <summary>Merkt sich KI, Anzahl und Stil für das nächste Mal.</summary>
    private async Task RememberAsync(KiProfile ki, int count)
    {
        var current = _settings.Current;
        current.Training.GeneratorKiId = ki.Id;
        current.Training.GeneratorCount = count;
        current.Training.GeneratorStyle = Style.Trim();
        try
        {
            await _settings.SaveAsync(current, CancellationToken.None);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Einstellungen des Generators nicht gespeichert.");
        }
    }

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    [RelayCommand]
    private void KeepAll()
    {
        foreach (var item in Preview)
        {
            item.Keep = true;
        }
    }

    [RelayCommand]
    private void Discard(GeneratedExampleViewModel? item)
    {
        if (item is not null)
        {
            Preview.Remove(item);
            OnPropertyChanged(nameof(HasPreview));
        }
    }

    [RelayCommand]
    private void Apply()
    {
        var chosen = Preview.Where(p => p.Keep && p.Question.Trim().Length > 0 && p.Answer.Trim().Length > 0).Select(p => p.ToExample()).ToList();
        var added = _add(chosen);
        foreach (var item in Preview.Where(p => p.Keep).ToList())
        {
            Preview.Remove(item);
        }

        OnPropertyChanged(nameof(HasPreview));
        Status = $"{added} Beispiele in den Datensatz übernommen." + (Preview.Count > 0 ? $" {Preview.Count} ohne Häkchen bleiben in der Vorschau." : "");
    }

    [RelayCommand]
    private void ClearPreview()
    {
        Preview.Clear();
        OnPropertyChanged(nameof(HasPreview));
    }
}
