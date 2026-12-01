using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KiNexus.App.Services;
using KiNexus.Core.IO;
using KiNexus.Core.Models;
using KiNexus.Core.Video;
using KiNexus.Engines.HuggingFace;
using Microsoft.Extensions.Logging;

namespace KiNexus.App.ViewModels;

/// <summary>Ein Treffer der Suche, aufbereitet für die Liste.</summary>
public sealed record HfResultRow(HfModel Model)
{
    public string Name => Model.Name;
    public string Author => Model.Author;
    public string DownloadsText => DisplayFormat.Count(Model.Downloads);
    public string LikesText => DisplayFormat.Count(Model.Likes);
    public string DateText => DisplayFormat.Date(Model.LastModified);
    public string LicenseText => string.IsNullOrWhiteSpace(Model.License) ? "Lizenz unbekannt" : Model.License!;
    public bool IsGated => Model.Gated;

    /// <summary>
    /// Embedding-, Sprach-, Bild- oder Video-Modelle taugen nicht zum Chatten. Die Suche findet sie trotzdem.
    /// Geprüft werden die Art (pipeline_tag), die Schlagwörter und die Architektur im Kopf der GGUF-Datei.
    /// </summary>
    public bool IsNotChat => NotChatReason is not null;

    /// <summary>z.B. "ein Videomodell, Architektur ltxv" oder "feature-extraction". Null = Chat-Modell.</summary>
    public string? NotChatReason
    {
        get
        {
            if (ModelKinds.NonTextKind(Model.GgufArchitecture) is { } kind)
            {
                return $"{kind}, Architektur {Model.GgufArchitecture}";
            }

            if (Model.PipelineTag is { Length: > 0 } tag && tag is not ("text-generation" or "image-text-to-text" or "conversational" or "any-to-any"))
            {
                return tag;
            }

            return ModelKinds.NonTextTag(Model.Tags);
        }
    }

    /// <summary>
    /// Ein LTX-Videomodell: nicht zum Chatten, aber vielleicht für den Video-Tab (geprüft wird nach dem Download im GGUF-Kopf).
    /// Erkannt an der Architektur oder am Schlagwort "ltx-video".
    /// </summary>
    public bool IsLtxVideo => string.Equals(Model.GgufArchitecture, VideoModelCatalog.LtxArchitecture, StringComparison.OrdinalIgnoreCase)
                              || (Model.Tags ?? []).Any(tag => string.Equals(tag, "ltx-video", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Ein Bildmodell fürs Studio (FLUX.2 klein oder Z-Image): erkannt an der Architektur (flux, lumina2).
    /// Welches genau, prüft KI-Nexus nach dem Download in der Datei.
    /// </summary>
    public bool IsStudioImage => ImageModelCatalog.IsImageArchitecture(Model.GgufArchitecture);

    /// <summary>Kurzer Text für das Etikett in der Liste.</summary>
    public string KindBadge => IsLtxVideo ? "Videomodell (LTX)" : IsStudioImage ? "Bildmodell (FLUX / Z-Image)" : "kein Chat-Modell";

    public string KindTooltip => IsLtxVideo
        ? "Videomodell: nutzbar im Studio, wenn es LTX-2.3 ist. KI-Nexus prüft das nach dem Download."
        : IsStudioImage
            ? "Bildmodell: nutzbar im Studio, wenn es FLUX.2 klein oder Z-Image ist. KI-Nexus prüft das nach dem Download."
            : $"Art: {NotChatReason}. Zum Chatten nicht geeignet.";

    /// <summary>Für Screenreader: Die Liste liest diesen Text vor.</summary>
    public override string ToString() => Model.Id;
}

/// <summary>Eine Quantisierung zum Herunterladen, mit Ampel.</summary>
/// <param name="ConversionQuant">Gesetzt = safetensors laden und in diese Stufe umwandeln (K3).</param>
/// <param name="EstimatedBytes">Beim Umwandeln: geschätzte Grösse des Ergebnisses.</param>
public sealed record HfOptionRow(HfQuantOption Option, FitEstimate Fit, string? ConversionQuant = null, long EstimatedBytes = 0)
{
    public string Label => Option.Label;

    public bool IsConversion => ConversionQuant is not null;

    public string SizeText => IsConversion
        ? $"ca. {DisplayFormat.Bytes(EstimatedBytes)}"
        : DisplayFormat.Bytes(Option.TotalBytes);
    public string PartsText => IsConversion ? $"lädt {DisplayFormat.Bytes(Option.TotalBytes)}, wandelt um"
        : Option.IsSplit ? $"{Option.Files.Count} Teile" : "";
    public bool IsRecommended => Option.IsRecommended;

    public override string ToString() => Label;
}

/// <summary>Ein Zusatz (Stimme, Musikmodell, LoRA) mit Fortschritt beim Laden.</summary>
public sealed partial class HfExtraRow(HfExtraOption option, bool exists) : ObservableObject
{
    public HfExtraOption Option { get; } = option;
    public string Label => Option.Label;
    public string KindText => Option.KindText;
    public string SizeText => DisplayFormat.Bytes(Option.TotalBytes);
    public string TargetText => "models/" + Option.Files[0].Target;

    [ObservableProperty] private bool _exists = exists;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _progressText = "";

    public override string ToString() => Label;
}

/// <summary>
/// Hugging Face (Bauplan 8.3): GGUF-Modelle suchen, Quantisierung mit Ampel wählen, herunterladen
/// (Pause, Fortsetzen, Prüfsumme). Optional ein Token für gesperrte Modelle, verschlüsselt mit DPAPI.
/// </summary>
public sealed partial class HuggingFaceViewModel : ObservableObject
{
    private const int ResultLimit = 30;

    private readonly CreateHubViewModel _hub;
    private readonly HuggingFaceClient _client;
    private readonly ModelDownloader _downloader;
    private readonly SecretStore _tokenStore;
    private readonly IShellService _shell;
    private readonly ILogger<HuggingFaceViewModel> _logger;
    private readonly IDialogService _dialogs;
    private readonly IModelConverter _converter;
    private readonly HfExtraDownloader _extraDownloader;
    private CancellationTokenSource? _filesRequest;

    /// <summary>config.json des gewählten Repositorys (nur beim Umwandeln gelesen).</summary>
    private HfModelConfig? _config;

    public HuggingFaceViewModel(CreateHubViewModel hub, HuggingFaceClient client, ModelDownloader downloader, SecretStore tokenStore,
        IShellService shell, IDialogService dialogs, IModelConverter converter, HfExtraDownloader extraDownloader, ILogger<HuggingFaceViewModel> logger)
    {
        _hub = hub;
        _extraDownloader = extraDownloader;
        _converter = converter;
        _dialogs = dialogs;
        _client = client;
        _downloader = downloader;
        _tokenStore = tokenStore;
        _shell = shell;
        _logger = logger;
        _hasToken = tokenStore.HasSecret;

        downloader.JobsChanged += (_, _) => hub.Post(SyncDownloads);
        downloader.RestorePending();
        SyncDownloads();
    }

    // ----------------------------------------------------------- Suche

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private string _query = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private bool _isSearching;

    [ObservableProperty] private string _searchInfo = "Suche nach einem Modell, z.B. \"qwen3\", \"gemma 3\" oder \"llama 3.2\". Oben links wählst du, was gezeigt wird.";

    /// <summary>Was die Suche zeigt (K3): GGUF, Chat in jedem Format (wird umgewandelt), Bilder verstehen, Bild, Video.</summary>
    public IReadOnlyList<SettingChoice> FilterChoices { get; } =
    [
        new(nameof(HfSearchFilter.Gguf), "GGUF (sofort nutzbar)"),
        new(nameof(HfSearchFilter.ChatAnyFormat), "Chat, alle Formate (wird umgewandelt)"),
        new(nameof(HfSearchFilter.Vision), "Versteht Bilder"),
        new(nameof(HfSearchFilter.Image), "Bildmodelle (Studio)"),
        new(nameof(HfSearchFilter.Video), "Videomodelle (Studio)"),
        new(nameof(HfSearchFilter.Voice), "Stimmen (Piper, Mixer)"),
        new(nameof(HfSearchFilter.Music), "Musik und LoRAs (ACE-Step, Mixer)"),
    ];

    /// <summary>Stimmen oder Musik: andere Dateiliste (keine Quantisierungen, keine Ampel).</summary>
    public bool IsExtraMode => Filter is nameof(HfSearchFilter.Voice) or nameof(HfSearchFilter.Music);

    partial void OnFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsExtraMode));
        SearchInfo = value switch
        {
            nameof(HfSearchFilter.Voice) => "Stimmen für Piper suchen, z.B. \"german\", \"de_DE\" oder einen Namen. Sie erscheinen danach im Mixer → Stimmen.",
            nameof(HfSearchFilter.Music) => "Musikmodelle und LoRAs für ACE-Step suchen, z.B. \"ace-step\" oder \"ace-step lora\". Sie erscheinen danach im Mixer → Musik.",
            _ => SearchInfo,
        };
    }

    [ObservableProperty] private string _filter = nameof(HfSearchFilter.Gguf);

    public ObservableCollection<HfResultRow> Results { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private HfResultRow? _selectedResult;

    public bool HasSelection => SelectedResult is not null;

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task SearchAsync()
    {
        IsSearching = true;
        SearchInfo = "Suche läuft …";
        try
        {
            var filter = Enum.TryParse<HfSearchFilter>(Filter, out var parsed) ? parsed : HfSearchFilter.Gguf;
            var models = await _client.SearchAsync(Query, ResultLimit, CancellationToken.None, filter);
            Results.Clear();
            foreach (var model in models)
            {
                Results.Add(new HfResultRow(model));
            }

            SearchInfo = models.Count == 0
                ? "Nichts gefunden. Versuch es mit einem kürzeren Begriff."
                : $"{models.Count} Modelle, die beliebtesten zuerst. Klick eines an, um seine Dateien zu sehen.";
            SelectedResult = null;
        }
        catch (HuggingFaceException ex)
        {
            SearchInfo = ex.Message;
        }
        finally
        {
            IsSearching = false;
        }
    }

    private bool CanSearch => !IsSearching;

    // ----------------------------------------------------------- Dateien des gewählten Modells

    public ObservableCollection<HfOptionRow> Options { get; } = [];

    [ObservableProperty] private bool _isLoadingFiles;
    [ObservableProperty] private string _filesInfo = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProjector), nameof(ProjectorText))]
    private HfFile? _projector;

    /// <summary>Den Bild-Projektor mitladen? Ohne ihn versteht die KI keine Bilder.</summary>
    [ObservableProperty] private bool _includeProjector = true;

    public bool HasProjector => Projector is not null;

    public string ProjectorText => Projector is null ? "" : $"Bild-Projektor mitladen ({Projector.FileName}, {DisplayFormat.Bytes(Projector.Size)}): Damit versteht die KI Bilder.";

    partial void OnSelectedResultChanged(HfResultRow? value)
    {
        if (IsExtraMode)
        {
            Options.Clear();
            _ = LoadExtrasAsync(value);
            return;
        }

        ExtraOptions.Clear();
        _ = LoadFilesAsync(value);
    }

    // ----------------------------------------------------------- Stimmen und Musik (Mixer)

    public ObservableCollection<HfExtraRow> ExtraOptions { get; } = [];

    private async Task LoadExtrasAsync(HfResultRow? row)
    {
        _filesRequest?.Cancel();
        ExtraOptions.Clear();
        FilesInfo = "";
        if (row is null)
        {
            return;
        }

        using var request = _filesRequest = new CancellationTokenSource();
        IsLoadingFiles = true;
        try
        {
            var files = await _client.GetTreeAsync(row.Model.Id, request.Token);
            var options = Filter == nameof(HfSearchFilter.Voice) ? HfExtras.PiperVoices(files) : HfExtras.Music(row.Model.Id, files);
            foreach (var option in options)
            {
                ExtraOptions.Add(new HfExtraRow(option, option.Files.All(f => System.IO.File.Exists(System.IO.Path.Combine(_hub.ModelsDirectory, f.Target)))));
            }

            FilesInfo = options.Count == 0
                ? (Filter == nameof(HfSearchFilter.Voice)
                    ? "Hier gibt es keine Piper-Stimme (gesucht: .onnx mit passender .onnx.json)."
                    : "Hier gibt es kein ACE-Step-Modell oder LoRA als safetensors (GGUF-Musikmodelle sind für andere Programme).")
                : $"Lizenz: {row.LicenseText}. "
                  + (Filter == nameof(HfSearchFilter.Voice)
                      ? "Piper-Stimmen sind klein und laufen auf dem Prozessor. Nach dem Laden stehen sie im Mixer → Stimmen und in den Feineinstellungen der KI."
                      : "Musikmodelle (ganz) ersetzen ACE-Step 1.5 Turbo, LoRAs geben einen Stil dazu. Beides wählst du danach im Mixer → Musik. "
                        + "Nur ACE-Step 1.5 passt (die Dateien von ACE-Step 1.0 nicht). LoRAs sind ein Versuch: Nicht jedes Format kennt ComfyUI.");
            if (row.IsGated && !HasToken)
            {
                FilesInfo += " Dieses Repository ist gesperrt (gated): Bedingungen auf Hugging Face akzeptieren und unten einen Token hinterlegen.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Ein anderes Repository wurde gewählt.
        }
        catch (HuggingFaceException ex)
        {
            FilesInfo = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_filesRequest, request))
            {
                IsLoadingFiles = false;
                _filesRequest = null;
            }
        }
    }

    [RelayCommand]
    private async Task DownloadExtraAsync(HfExtraRow row)
    {
        if (SelectedResult is not { } result || row.IsLoading)
        {
            return;
        }

        if (row.Exists && !_dialogs.Confirm("Schon da", $"{row.Label} liegt schon in models. Nochmals laden?", "Nochmals laden"))
        {
            return;
        }

        if (!row.Exists && !_dialogs.Confirm("Herunterladen", $"{row.KindText} „{row.Label}“ aus {result.Model.Id} ({row.SizeText}) nach {row.TargetText} laden?",
                "Herunterladen"))
        {
            return;
        }

        row.IsLoading = true;
        try
        {
            var progress = new Progress<(long Done, long Total)>(p =>
                row.ProgressText = p.Total > 0 ? $"{p.Done * 100 / p.Total} % ({DisplayFormat.Bytes(p.Done)})" : DisplayFormat.Bytes(p.Done));
            await _extraDownloader.DownloadAsync(result.Model.Id, row.Option, _hub.ModelsDirectory, progress, CancellationToken.None);
            row.Exists = true;
            row.ProgressText = "Fertig";
            _hub.ShowNotice($"{row.Label} ist geladen und steht im Mixer bereit.", isError: false);
        }
        catch (Exception ex) when (ex is HuggingFaceException or HttpRequestException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Zusatz-Download fehlgeschlagen.");
            row.ProgressText = "Fehler";
            _hub.ShowNotice("Laden fehlgeschlagen: " + ex.Message, isError: true);
        }
        finally
        {
            row.IsLoading = false;
        }
    }

    private async Task LoadFilesAsync(HfResultRow? row)
    {
        _filesRequest?.Cancel();
        Options.Clear();
        Projector = null;
        FilesInfo = "";
        _config = null;
        if (row is null)
        {
            return;
        }

        using var request = _filesRequest = new CancellationTokenSource();
        IsLoadingFiles = true;
        try
        {
            var files = await _client.GetFilesAsync(row.Model.Id, request.Token);
            if (request.IsCancellationRequested)
            {
                return;
            }

            Projector = files.Projectors.FirstOrDefault();
            var projectorBytes = Projector?.Size ?? 0;
            // Ampel mit Gründen (K2): Architektur, Zugang, Projektor, Grösse – und bei „zu gross“ die kleinere Variante, die passt.
            var alternatives = files.Options.Select(o => (o.Label, o.TotalBytes)).ToList();
            var wantsVision = ModelKinds.WantsVision(row.Model.PipelineTag, row.Model.Tags);
            foreach (var option in files.Options)
            {
                var candidate = new ModelCandidate(row.Model.GgufArchitecture, option.TotalBytes, projectorBytes,
                    WantsVision: wantsVision, Gated: row.IsGated, HasToken: HasToken);
                Options.Add(new HfOptionRow(option, _hub.Estimate(candidate, 8192, alternatives)));
            }

            if (files.Options.Count == 0 && files.CanConvert)
            {
                await AddConversionOptionsAsync(row, files, wantsVision, request.Token);
                return;
            }

            var recommended = files.Options.FirstOrDefault(o => o.IsRecommended)?.Label;
            FilesInfo = files.Options.Count == 0
                ? "In diesem Repository gibt es weder GGUF-Modelle noch safetensors mit config.json zum Umwandeln."
                : $"Lizenz: {row.LicenseText}. Q4_K_M ist meist ein guter Standard: klein und kaum schlechter als das Original."
                  + (recommended is not null && recommended != HuggingFaceProtocol.RecommendedQuant ? $" Das gibt es hier nicht, darum ist {recommended} empfohlen." : "")
                  + " Die Ampel ist eine Schätzung für 8192 Token Kontext.";
            if (row.IsLtxVideo)
            {
                FilesInfo = $"Lizenz: {row.LicenseText}. Videomodell (LTX): Nach dem Download prüft KI-Nexus, ob es LTX-2.3 ist, und bietet es im Studio an. "
                    + "distilled (8 Schritte) ist schnell, dev (20 Schritte) genauer. Q4_K_M ist ein guter Standard, Q2_K/Q3_K sind kleiner und etwas ungenauer. "
                    + CompanionInfo(row, files.Options.FirstOrDefault()?.Files[0].FileName ?? "") + " Die Ampel unten gilt nur für Sprachmodelle.";
            }
            else if (row.IsStudioImage)
            {
                FilesInfo = $"Lizenz: {row.LicenseText}. Bildmodell: Nach dem Download prüft KI-Nexus, ob es FLUX.2 klein (4B oder 9B) oder Z-Image ist, "
                    + "und bietet es im Studio an. " + CompanionInfo(row, files.Options.FirstOrDefault()?.Files[0].FileName ?? "")
                    + " Q8_0 ist fast verlustfrei, Q4_K_M kleiner. Die Ampel unten gilt nur für Sprachmodelle.";
            }
            else if (row.IsNotChat)
            {
                FilesInfo += $" Achtung: Das ist kein Chat-Modell ({row.NotChatReason}). KI-Nexus kann damit nicht chatten.";
            }
            if (row.IsGated && !HasToken)
            {
                FilesInfo += " Dieses Modell ist gesperrt (gated): Akzeptiere die Bedingungen auf Hugging Face und hinterlege unten einen Token.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Ein anderes Modell wurde gewählt.
        }
        catch (HuggingFaceException ex)
        {
            FilesInfo = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_filesRequest, request))
            {
                IsLoadingFiles = false;
                _filesRequest = null;
            }
        }
    }

    /// <summary>
    /// K3: Es gibt nur safetensors. config.json lesen, prüfen, ob llama.cpp die Architektur umwandeln kann,
    /// und Q4_K_M, Q5_K_M und Q8_0 mit geschätzter Grösse und Ampel anbieten.
    /// </summary>
    private async Task AddConversionOptionsAsync(HfResultRow row, HfRepoFiles files, bool wantsVision, CancellationToken ct)
    {
        _config = await _client.GetConfigAsync(row.Model.Id, ct);
        if (ct.IsCancellationRequested)
        {
            return;
        }

        var architecture = _config.Architectures.FirstOrDefault();
        var supported = architecture is null ? false : _converter.Supports(architecture);
        var estimates = ConversionQuants.All
            .Select(quant => (Label: quant, Bytes: ConversionQuants.EstimateBytes(files.SafetensorsBytes, quant, _config.BytesPerWeight)))
            .ToList();
        foreach (var (quant, bytes) in estimates)
        {
            var candidate = new ModelCandidate(null, bytes, 0, IsGguf: false, WantsVision: wantsVision || _config.HasVision, Gated: row.IsGated,
                HasToken: HasToken, SourceArchitecture: architecture, ConvertSupported: supported);
            var option = new HfQuantOption($"{quant} (umwandeln)", files.ConversionFiles!, quant == HuggingFaceProtocol.RecommendedQuant);
            Options.Add(new HfOptionRow(option, _hub.Estimate(candidate, 8192, estimates), quant, bytes));
        }

        FilesInfo = $"Lizenz: {row.LicenseText}. Hier gibt es kein GGUF, nur das Original (safetensors, {DisplayFormat.Bytes(files.SafetensorsBytes)}, "
            + $"Architektur {architecture ?? "unbekannt"}). KI-Nexus lädt es und wandelt es in GGUF um: Q4_K_M ist ein guter Standard. "
            + (supported == false ? "Achtung: Diese Architektur kann llama.cpp nicht umwandeln. " : "")
            + (_converter.Problem() is { } problem ? problem + " " : "")
            + (_config.HasVision ? "Der Bild-Projektor wird mit umgewandelt, wenn es geht. " : "")
            + "Die Ampel gilt für das Ergebnis mit 8192 Token Kontext.";
    }

    /// <summary>K4: Welche Zusatzdateien automatisch mitkommen, z.B. "Text-Encoder Qwen3 4B und VAE FLUX.2 kommen automatisch mit (7.8 GB)."</summary>
    private string CompanionInfo(HfResultRow row, string fileName)
    {
        var all = CompanionCatalog.For(row.Model.Id, fileName, row.IsStudioImage, row.IsLtxVideo);
        var missing = CompanionCatalog.Missing(all, _hub.ModelsDirectory);
        return all.Count == 0 ? ""
            : missing.Count == 0 ? "Text-Encoder und VAE sind schon da."
            : $"{string.Join(", ", missing.Select(c => c.Description))} fehlen noch und kommen automatisch mit ({DisplayFormat.Bytes(missing.Sum(c => c.File.Size))}).";
    }

    /// <summary>Öffnet das gewählte Modell (oder die GGUF-Liste) im Browser. Die Datei kann man danach per Drag &amp; Drop importieren.</summary>
    [RelayCommand]
    private void OpenOnHuggingFace()
    {
        var uri = SelectedResult is { } row
            ? _client.WebPage(row.Model.Id)
            : new Uri(HuggingFaceClient.DefaultBaseUri, "models?library=gguf&sort=downloads");
        _shell.OpenUrl(uri);
    }

    [RelayCommand]
    private void Download(HfOptionRow row)
    {
        if (SelectedResult is not { } result)
        {
            return;
        }

        // Bildmodell fürs Studio: kurz nachfragen, es ist kein Chat-Modell.
        if (result.IsStudioImage)
        {
            if (!_dialogs.Confirm("Bildmodell herunterladen",
                    $"{result.Model.Id} ({row.Label}) ist ein Bildmodell fürs Studio, kein Chat-Modell. Der Download braucht {row.SizeText}. "
                    + CompanionInfo(result, row.Option.Files[0].FileName) + " Herunterladen?", "Herunterladen"))
            {
                return;
            }
        }

        // Videomodell (LTX): für den Video-Tab. Trotzdem nachfragen, es sind viele Gigabyte.
        else if (result.IsLtxVideo)
        {
            if (!_dialogs.Confirm("Videomodell herunterladen",
                    $"{result.Model.Id} ({row.Label}) ist ein Videomodell für den Video-Tab, kein Chat-Modell. Der Download braucht {row.SizeText}. "
                    + CompanionInfo(result, row.Option.Files[0].FileName) + " Herunterladen?", "Herunterladen"))
            {
                return;
            }
        }

        // Kein Chat-Modell (z.B. ein Bildmodell): lieber nachfragen, bevor viele Gigabyte geladen werden.
        else if (result.NotChatReason is { } reason && !_dialogs.Confirm("Kein Chat-Modell",
                $"{result.Model.Id} ist kein Chat-Modell ({reason}). KI-Nexus kann damit wahrscheinlich nicht chatten. "
                + $"Der Download braucht {row.SizeText}. Trotzdem herunterladen?", "Trotzdem laden"))
        {
            return;
        }

        // K3: Umwandeln braucht die Python-Umgebung vom Training. Fehlt sie, zuerst einrichten (eigenes Fenster), dann nochmals klicken.
        HfConversion? conversion = null;
        if (row.ConversionQuant is { } quant)
        {
            if (row.Fit.IsBlocked)
            {
                FilesInfo = "Umwandeln geht nicht: " + row.Fit.Explanation;
                return;
            }

            if (_converter.Problem() is { } problem)
            {
                if (_dialogs.Confirm("Umwandeln einrichten", problem + " Jetzt einrichten? Danach nochmals auf Herunterladen klicken.", "Einrichten"))
                {
                    _shell.RunScriptInWindow(System.IO.Path.Combine(_hub.ProjectRoot, "scripts", "setup-training.ps1"), "");
                }

                return;
            }

            if (!_dialogs.Confirm("Herunterladen und umwandeln",
                    $"{result.Model.Id} wird geladen ({DisplayFormat.Bytes(row.Option.TotalBytes)}) und in {quant} umgewandelt (Ergebnis ca. {DisplayFormat.Bytes(row.EstimatedBytes)}). "
                    + "Das Umwandeln dauert je nach Grösse einige Minuten und braucht kurz zusätzlichen Platz. Die Originale werden danach gelöscht.", "Herunterladen"))
            {
                return;
            }

            conversion = new HfConversion(quant, _config?.HasVision == true);
        }

        // K4: Text-Encoder und VAE für Bild- und Videomodelle kommen automatisch mit (nur die fehlenden).
        var companions = row.IsConversion ? [] : CompanionCatalog.Missing(
            CompanionCatalog.For(result.Model.Id, row.Option.Files[0].FileName, result.IsStudioImage, result.IsLtxVideo), _hub.ModelsDirectory);

        var projector = IncludeProjector && !row.IsConversion ? Projector : null;
        var job = _downloader.Start(new DownloadPlan(result.Model.Id, row.Label, row.Option.Files, projector, result.Model.License,
            conversion, companions.Count > 0 ? companions : null));
        _logger.LogInformation("Download {Id} gestartet ({Repo}, {Label}).", job.Id, result.Model.Id, row.Label);
    }

    // ----------------------------------------------------------- Downloads

    public ObservableCollection<DownloadItemViewModel> Downloads { get; } = [];

    public bool HasDownloads => Downloads.Count > 0;

    private void SyncDownloads()
    {
        var jobs = _downloader.Jobs;
        foreach (var item in Downloads.Where(d => !jobs.Contains(d.Job)).ToList())
        {
            item.Detach();
            Downloads.Remove(item);
        }

        foreach (var job in jobs.Where(j => Downloads.All(d => d.Job != j)))
        {
            Downloads.Insert(0, new DownloadItemViewModel(job, _downloader, _hub));
        }

        OnPropertyChanged(nameof(HasDownloads));
    }

    // ----------------------------------------------------------- Token

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TokenStatus))]
    private bool _hasToken;

    public string TokenStatus => HasToken
        ? "Token gespeichert, verschlüsselt mit Windows (DPAPI). Nur dein Windows-Konto kann ihn lesen."
        : "Kein Token gespeichert. Nur nötig für gesperrte Modelle (z.B. von Meta oder Google).";

    /// <summary>Der Token kommt aus einem PasswordBox (nicht gebunden, damit er nicht im Speicher herumliegt).</summary>
    public void SaveToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        _tokenStore.Save(token);
        HasToken = true;
        _hub.ShowNotice("Token gespeichert (verschlüsselt).", isError: false);
    }

    [RelayCommand]
    private void DeleteToken()
    {
        _tokenStore.Delete();
        HasToken = false;
        _hub.ShowNotice("Token gelöscht.", isError: false);
    }

    public Task RefreshAsync()
    {
        HasToken = _tokenStore.HasSecret;
        return Task.CompletedTask;
    }
}
