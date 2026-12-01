using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using KiNexus.Core;
using KiNexus.Core.Models;
using Microsoft.Extensions.Logging;

namespace KiNexus.Engines.HuggingFace;

public enum DownloadState
{
    Running,
    Paused,
    Verifying,

    /// <summary>safetensors werden in GGUF umgewandelt (Bauplan K3).</summary>
    Converting,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>
/// Was zu einem Download gehört. Liegt als download.json im Download-Ordner, damit er nach einem Neustart weitergehen kann.
/// </summary>
/// <param name="Conversion">Gesetzt = die Dateien sind safetensors und werden danach in GGUF umgewandelt (Bauplan K3).</param>
/// <param name="Companions">Zusatzdateien aus anderen Repositories, die das Modell braucht (Text-Encoder, VAE, Projektor; Bauplan K4).</param>
public sealed record DownloadPlan(string Repo, string Label, IReadOnlyList<HfFile> ModelFiles, HfFile? Projector, string? License,
    HfConversion? Conversion = null, IReadOnlyList<HfCompanion>? Companions = null)
{
    [JsonIgnore]
    public IEnumerable<HfFile> AllFiles => Projector is null ? ModelFiles : [.. ModelFiles, Projector];

    [JsonIgnore]
    public IReadOnlyList<HfCompanion> CompanionFiles => Companions ?? [];

    [JsonIgnore]
    public long TotalBytes => AllFiles.Sum(f => f.Size) + CompanionFiles.Sum(c => c.File.Size);
}

/// <summary>Umwandeln nach dem Download: Ziel-Stufe (Q4_K_M, Q5_K_M, Q8_0) und ob ein Bild-Projektor mit soll.</summary>
public sealed record HfConversion(string Quant, bool WithProjector);

/// <summary>
/// Eine Zusatzdatei aus einem (oft anderen) Repository.
/// </summary>
/// <param name="TargetFolder">Ziel unter models/, z.B. "image/text_encoders". Null = in den Ordner des Modells.</param>
/// <param name="IsProjector">Ist der Bild-Projektor des Modells (kommt in model.json als mmproj).</param>
public sealed record HfCompanion(string Repo, HfFile File, string? TargetFolder, bool IsProjector = false)
{
    /// <summary>Für die Anzeige, z.B. "Text-Encoder qwen_3_4b.safetensors".</summary>
    public string Description { get; init; } = File.FileName;
}

/// <summary>Ein Download. Die Werte ändern sich im Hintergrund, <see cref="Changed"/> meldet das (nicht im UI-Thread).</summary>
public sealed class DownloadJob
{
    internal DownloadJob(string id, string stagingDirectory, DownloadPlan plan)
    {
        Id = id;
        StagingDirectory = stagingDirectory;
        Plan = plan;
    }

    /// <summary>Gleichzeitig der Ordnername unter models/.</summary>
    public string Id { get; }

    public DownloadPlan Plan { get; }

    public string StagingDirectory { get; }

    public DownloadState State { get; internal set; } = DownloadState.Paused;

    public long BytesDone { get; internal set; }

    public long TotalBytes => Plan.TotalBytes;

    public double BytesPerSecond { get; internal set; }

    public string? Error { get; internal set; }

    /// <summary>Was gerade passiert, z.B. "Lade Text-Encoder …" oder "Verkleinere auf Q4_K_M (2/2) …". Leer = normaler Download.</summary>
    public string StatusText { get; internal set; } = "";

    /// <summary>Das fertige Modell in models/, sobald alles geprüft ist.</summary>
    public LocalModel? Result { get; internal set; }

    public event EventHandler? Changed;

    internal CancellationTokenSource? Cancellation { get; set; }

    internal Task Worker { get; set; } = Task.CompletedTask;

    internal bool CancelRequested { get; set; }

    internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Lädt GGUF-Dateien von Hugging Face nach models/.downloads/&lt;id&gt;/ (als .part-Dateien).
/// Pause und Fortsetzen gehen über HTTP-Range (ab dem Byte weiterladen, wo es aufgehört hat).
/// Danach prüft er die SHA-256-Prüfsumme und verschiebt alles nach models/&lt;id&gt;/.
/// </summary>
public sealed class ModelDownloader(HuggingFaceClient client, ModelLibrary library, ILogger<ModelDownloader> logger, IModelConverter? converter = null)
{
    private const string CompanionsFolder = "zusatz";

    private const string PlanFileName = "download.json";
    private const int BufferSize = 1024 * 1024;
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Mindestens so viel Platz soll nach dem Download frei bleiben.</summary>
    private const long FreeSpaceReserve = 2L * 1024 * 1024 * 1024;

    /// <summary>So oft versucht er es bei einer hängenden oder abgebrochenen Verbindung, bevor er aufgibt.</summary>
    internal int MaxAttempts { get; init; } = 5;

    /// <summary>Kommen so lange keine Daten, gilt die Verbindung als hängend und wird neu aufgebaut (ab demselben Byte).</summary>
    internal TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Wartezeit vor dem ersten neuen Versuch. Danach jedes Mal doppelt so lang.</summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    private readonly List<DownloadJob> _jobs = [];

    public IReadOnlyList<DownloadJob> Jobs
    {
        get
        {
            lock (_jobs)
            {
                return [.. _jobs];
            }
        }
    }

    /// <summary>Ein Download kam dazu oder wurde entfernt.</summary>
    public event EventHandler? JobsChanged;

    /// <summary>Angefangene Downloads vom letzten Mal wieder in die Liste holen (pausiert).</summary>
    public void RestorePending()
    {
        if (!Directory.Exists(library.DownloadsDirectory))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(library.DownloadsDirectory))
        {
            var planFile = Path.Combine(folder, PlanFileName);
            var id = Path.GetFileName(folder);
            if (!File.Exists(planFile) || Find(id) is not null)
            {
                continue;
            }

            try
            {
                var plan = JsonSerializer.Deserialize<DownloadPlan>(File.ReadAllText(planFile), JsonDefaults.Options);
                if (plan is not null)
                {
                    var job = new DownloadJob(id, folder, plan) { BytesDone = BytesOnDisk(folder, plan) };
                    Add(job);
                }
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "Angefangener Download {Folder} ist nicht lesbar.", folder);
            }
        }
    }

    /// <summary>Startet einen neuen Download. Gibt es denselben schon (angefangen), geht er dort weiter.</summary>
    public DownloadJob Start(DownloadPlan plan)
    {
        // Beim Umwandeln ist die erste Datei z.B. config.json: Der Ordner heisst dann nach Repository und Stufe.
        var id = ModelImporter.FolderNameFor(plan.Conversion is { } conversion
            ? $"{plan.Repo[(plan.Repo.IndexOf('/') + 1)..]}-{conversion.Quant}.gguf"
            : plan.ModelFiles[0].FileName);
        var existing = Find(id);
        if (existing is not null && existing.Plan.Repo == plan.Repo)
        {
            Resume(existing);
            return existing;
        }

        if (existing is not null || Directory.Exists(Path.Combine(library.Directory, id)))
        {
            id = UniqueId(id);
        }

        var staging = Path.Combine(library.DownloadsDirectory, id);
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, PlanFileName), JsonSerializer.Serialize(plan, JsonDefaults.Options));

        var job = new DownloadJob(id, staging, plan) { BytesDone = BytesOnDisk(staging, plan) };
        Add(job);
        Resume(job);
        return job;
    }

    public void Pause(DownloadJob job)
    {
        if (job.State == DownloadState.Running)
        {
            job.Cancellation?.Cancel();
        }
    }

    public void Resume(DownloadJob job)
    {
        if (job.State is DownloadState.Running or DownloadState.Verifying or DownloadState.Completed or DownloadState.Cancelled)
        {
            return;
        }

        job.Error = null;
        job.CancelRequested = false;
        job.State = DownloadState.Running;
        job.Cancellation = new CancellationTokenSource();
        job.RaiseChanged();
        var token = job.Cancellation.Token;
        job.Worker = Task.Run(() => RunAsync(job, token));
    }

    /// <summary>Bricht ab und löscht die angefangenen Dateien.</summary>
    public async Task CancelAsync(DownloadJob job)
    {
        job.CancelRequested = true;
        job.Cancellation?.Cancel();
        await job.Worker.ConfigureAwait(false);

        if (job.State != DownloadState.Completed)
        {
            TryDeleteDirectory(job.StagingDirectory);
            job.State = DownloadState.Cancelled;
            job.RaiseChanged();
        }

        Remove(job);
    }

    /// <summary>Fertige, abgebrochene oder fehlgeschlagene Downloads aus der Liste nehmen.</summary>
    public void Dismiss(DownloadJob job)
    {
        if (job.State is DownloadState.Completed or DownloadState.Cancelled)
        {
            Remove(job);
        }
    }

    /// <summary>Für den Fortschritt: Wie viel liegt schon auf der Festplatte?</summary>
    internal static long BytesOnDisk(string staging, DownloadPlan plan) =>
        plan.AllFiles.Sum(file => OnDisk(staging, file))
        + plan.CompanionFiles.Sum(c => OnDisk(Path.Combine(staging, CompanionsFolder), c.File));

    private static long OnDisk(string folder, HfFile file)
    {
        var done = Path.Combine(folder, file.FileName);
        var part = done + ".part";
        return File.Exists(done) ? file.Size : File.Exists(part) ? Math.Min(file.Size, new FileInfo(part).Length) : 0;
    }

    /// <summary>Wohin eine Zusatzdatei am Ende kommt (null = in den Modell-Ordner, steht erst bei Finish fest).</summary>
    private string? CompanionTarget(HfCompanion companion) =>
        companion.TargetFolder is null ? null : Path.Combine(library.Directory, companion.TargetFolder, companion.File.FileName);

    private async Task RunAsync(DownloadJob job, CancellationToken ct)
    {
        try
        {
            if (FreeSpaceProblem(job) is { } problem)
            {
                job.Error = problem;
                job.State = DownloadState.Failed;
                return;
            }

            var finishedBytes = 0L;
            foreach (var file in job.Plan.AllFiles)
            {
                await DownloadFileAsync(job, job.Plan.Repo, file, job.StagingDirectory, finishedBytes, ct).ConfigureAwait(false);
                finishedBytes += file.Size;
            }

            // Zusatzdateien (K4): schon vorhandene werden nicht nochmals geladen.
            var companions = Path.Combine(job.StagingDirectory, CompanionsFolder);
            foreach (var companion in job.Plan.CompanionFiles)
            {
                if (CompanionTarget(companion) is not { } target || !File.Exists(target))
                {
                    Directory.CreateDirectory(companions);
                    job.StatusText = $"Lade {companion.Description} …";
                    await DownloadFileAsync(job, companion.Repo, companion.File, companions, finishedBytes, ct).ConfigureAwait(false);
                }

                finishedBytes += companion.File.Size;
            }

            job.StatusText = "";
            ConversionResult? converted = null;
            if (job.Plan.Conversion is { } conversion)
            {
                converted = await ConvertAsync(job, conversion, ct).ConfigureAwait(false);
            }

            job.Result = Finish(job, converted);
            job.State = DownloadState.Completed;
            job.BytesPerSecond = 0;
            logger.LogInformation("Download {Id} von {Repo} fertig.", job.Id, job.Plan.Repo);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.State = job.CancelRequested ? DownloadState.Cancelled : DownloadState.Paused;
            job.BytesPerSecond = 0;
            job.BytesDone = BytesOnDisk(job.StagingDirectory, job.Plan);
        }
        catch (Exception ex) when (ex is HuggingFaceException or IOException or InvalidDataException or UnauthorizedAccessException
                                       or HttpRequestException or TimeoutException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Download {Id} fehlgeschlagen.", job.Id);
            job.Error = ex is HttpRequestException or TimeoutException or IOException and not FileNotFoundException
                ? $"Die Verbindung ist abgebrochen oder die Festplatte meldet einen Fehler. \"Fortsetzen\" macht dort weiter. ({ex.Message})"
                : ex.Message;
            job.StatusText = "";
            job.State = DownloadState.Failed;
            job.BytesPerSecond = 0;
            job.BytesDone = BytesOnDisk(job.StagingDirectory, job.Plan);
        }
        finally
        {
            job.RaiseChanged();
        }
    }

    /// <summary>
    /// Umwandeln (K3): safetensors → GGUF im Arbeitsordner. Fehlt die Python-Umgebung, bleibt der Download stehen
    /// (Fehler mit Hinweis). Nach dem Einrichten macht „Fortsetzen“ hier weiter, ohne neu zu laden.
    /// </summary>
    private async Task<ConversionResult> ConvertAsync(DownloadJob job, HfConversion conversion, CancellationToken ct)
    {
        if (converter is null)
        {
            throw new InvalidOperationException("Umwandeln ist in dieser Version nicht eingerichtet.");
        }

        if (converter.Problem() is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        job.State = DownloadState.Converting;
        job.BytesPerSecond = 0;
        job.RaiseChanged();
        var baseName = job.Plan.Repo[(job.Plan.Repo.IndexOf('/') + 1)..];
        var result = await converter.ConvertAsync(job.StagingDirectory, baseName, conversion.Quant, conversion.WithProjector, text =>
        {
            job.StatusText = text;
            job.RaiseChanged();
        }, ct).ConfigureAwait(false);
        job.StatusText = "";
        return result;
    }

    private async Task DownloadFileAsync(DownloadJob job, string repo, HfFile file, string folder, long finishedBytes, CancellationToken ct)
    {
        var done = Path.Combine(folder, file.FileName);
        if (File.Exists(done))
        {
            return;
        }

        var part = done + ".part";
        var offset = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (offset > file.Size)
        {
            File.Delete(part);
            offset = 0;
        }

        for (var attempt = 1; offset < file.Size; attempt++)
        {
            try
            {
                offset = await ReceiveAsync(job, repo, file, part, offset, finishedBytes, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < MaxAttempts && !ct.IsCancellationRequested && IsTransient(ex))
            {
                // Hängt die Verbindung oder bricht sie ab: kurz warten und ab dem letzten Byte neu verbinden.
                offset = File.Exists(part) ? new FileInfo(part).Length : 0;
                logger.LogInformation("Download {Id}: {Reason} Versuch {Attempt} von {Max}, weiter ab Byte {Offset}.",
                    job.Id, ex.Message, attempt + 1, MaxAttempts, offset);
                job.BytesPerSecond = 0;
                job.BytesDone = finishedBytes + offset;
                job.RaiseChanged();
                await Task.Delay(RetryDelay * Math.Pow(2, attempt - 1), ct).ConfigureAwait(false);
                continue;
            }

            if (offset < file.Size)
            {
                break;
            }
        }

        if (offset != file.Size)
        {
            throw new InvalidDataException($"{file.FileName} ist unvollständig ({offset} von {file.Size} Bytes). \"Fortsetzen\" lädt den Rest.");
        }

        if (file.Sha256 is { Length: > 0 } expected)
        {
            job.State = DownloadState.Verifying;
            job.BytesPerSecond = 0;
            job.RaiseChanged();
            var actual = await HashAsync(part, ct).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidDataException($"Die Prüfsumme von {file.FileName} stimmt nicht. Die Datei ist beschädigt und wurde gelöscht. Bitte nochmals herunterladen.");
            }

            job.State = DownloadState.Running;
        }

        File.Move(part, done);
    }

    /// <summary>Lädt ab <paramref name="offset"/> und hängt an die .part-Datei an. Gibt die neue Länge zurück.</summary>
    private async Task<long> ReceiveAsync(DownloadJob job, string repo, HfFile file, string part, long offset, long finishedBytes, CancellationToken ct)
    {
        using var response = await client.OpenFileAsync(repo, file.Path, offset, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // Die Datei ist schon ganz da (oder der Server kennt die Länge anders): von vorne.
            File.Delete(part);
            return await ReceiveAsync(job, repo, file, part, 0, finishedBytes, ct).ConfigureAwait(false);
        }

        if (offset > 0 && response.StatusCode != HttpStatusCode.PartialContent)
        {
            // Der Server kann nicht fortsetzen und schickt die ganze Datei.
            logger.LogInformation("Server ignoriert Range für {File}. Download beginnt von vorne.", file.FileName);
            offset = 0;
        }

        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(part, offset > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true);

        var buffer = new byte[BufferSize];
        var position = offset;
        var clock = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        var lastBytes = position;
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            int read;
            stall.CancelAfter(StallTimeout);
            try
            {
                read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Seit {StallTimeout.TotalSeconds:F0} s kommen keine Daten mehr.");
            }

            if (read == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            position += read;

            var now = clock.Elapsed;
            if (now - lastReport >= ReportInterval)
            {
                var speed = (position - lastBytes) / (now - lastReport).TotalSeconds;
                job.BytesPerSecond = job.BytesPerSecond <= 0 ? speed : (job.BytesPerSecond * 0.7) + (speed * 0.3);
                job.BytesDone = finishedBytes + position;
                job.RaiseChanged();
                lastReport = now;
                lastBytes = position;
            }
        }

        job.BytesDone = finishedBytes + position;
        return position;
    }

    /// <summary>Lohnt sich ein neuer Versuch? Ja bei Netzwerk-Problemen, nein bei "nicht gefunden" oder "kein Zugriff".</summary>
    private static bool IsTransient(Exception ex) =>
        ex is TimeoutException or HttpRequestException
        || (ex is IOException and not FileNotFoundException and not DirectoryNotFoundException)
        || (ex is HuggingFaceException { InnerException: HttpRequestException });

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Alle Dateien sind geprüft: nach models/&lt;id&gt;/ verschieben und model.json schreiben.</summary>
    private LocalModel Finish(DownloadJob job, ConversionResult? converted)
    {
        var folder = library.CreateFolder(job.Id);
        string modelFile;
        string? projector;
        string source;
        if (converted is not null)
        {
            // Umgewandelt: nur das Ergebnis behalten (config.json, Tokenizer usw. stecken jetzt in der GGUF-Datei).
            File.Move(Path.Combine(job.StagingDirectory, converted.ModelFile), Path.Combine(folder, converted.ModelFile));
            if (converted.ProjectorFile is { } projectorFile)
            {
                File.Move(Path.Combine(job.StagingDirectory, projectorFile), Path.Combine(folder, projectorFile));
            }

            modelFile = converted.ModelFile;
            projector = converted.ProjectorFile;
            source = $"huggingface:{job.Plan.Repo} (umgewandelt nach {job.Plan.Conversion!.Quant})";
        }
        else
        {
            foreach (var file in job.Plan.AllFiles)
            {
                File.Move(Path.Combine(job.StagingDirectory, file.FileName), Path.Combine(folder, file.FileName));
            }

            modelFile = job.Plan.ModelFiles[0].FileName;
            projector = job.Plan.Projector?.FileName;
            source = $"huggingface:{job.Plan.Repo}/{job.Plan.ModelFiles[0].Path}";
        }

        // Zusatzdateien (K4) an ihren Platz. Gibt es dort schon eine gleichnamige Datei, bleibt die alte.
        foreach (var companion in job.Plan.CompanionFiles)
        {
            var staged = Path.Combine(job.StagingDirectory, CompanionsFolder, companion.File.FileName);
            if (!File.Exists(staged))
            {
                continue;
            }

            var target = CompanionTarget(companion) ?? Path.Combine(folder, companion.File.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target))
            {
                File.Delete(staged);
            }
            else
            {
                File.Move(staged, target);
            }

            if (companion is { IsProjector: true, TargetFolder: null } && projector is null)
            {
                projector = companion.File.FileName;
            }
        }

        var model = library.WriteManifestFor(folder, modelFile, projector, source, job.Plan.License);
        TryDeleteDirectory(job.StagingDirectory);
        if (Directory.Exists(library.DownloadsDirectory) && !Directory.EnumerateFileSystemEntries(library.DownloadsDirectory).Any())
        {
            TryDeleteDirectory(library.DownloadsDirectory);
        }

        return model;
    }

    /// <summary>Null, wenn genug Platz frei ist. Sonst die Meldung für die Oberfläche.</summary>
    private string? FreeSpaceProblem(DownloadJob job)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(library.Directory));
        if (string.IsNullOrEmpty(root))
        {
            return null;
        }

        var missing = job.TotalBytes - BytesOnDisk(job.StagingDirectory, job.Plan);

        // Umwandeln braucht kurz eine Zwischendatei (bf16) etwa so gross wie die safetensors.
        var conversion = job.Plan.Conversion is null ? 0 : job.Plan.ModelFiles.Where(f => f.FileName.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)).Sum(f => f.Size);
        var free = new DriveInfo(root).AvailableFreeSpace;
        return free - missing - conversion >= FreeSpaceReserve
            ? null
            : string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"Zu wenig Speicherplatz auf {root}: Der Download braucht noch {(missing + conversion) / 1e9:F1} GB{(conversion > 0 ? " (mit Umwandeln)" : "")}, frei sind {free / 1e9:F1} GB (2 GB sollen frei bleiben).");
    }

    private string UniqueId(string id)
    {
        for (var n = 2; ; n++)
        {
            var candidate = $"{id}-{n}";
            if (Find(candidate) is null && !Directory.Exists(Path.Combine(library.Directory, candidate)) && !Directory.Exists(Path.Combine(library.DownloadsDirectory, candidate)))
            {
                return candidate;
            }
        }
    }

    private DownloadJob? Find(string id)
    {
        lock (_jobs)
        {
            return _jobs.FirstOrDefault(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void Add(DownloadJob job)
    {
        lock (_jobs)
        {
            _jobs.Add(job);
        }

        JobsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Remove(DownloadJob job)
    {
        lock (_jobs)
        {
            _jobs.Remove(job);
        }

        JobsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void TryDeleteDirectory(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Download-Ordner {Folder} konnte nicht gelöscht werden.", folder);
        }
    }
}
