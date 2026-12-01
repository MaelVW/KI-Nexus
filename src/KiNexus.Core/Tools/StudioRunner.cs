using System.Globalization;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.Video;
using Microsoft.Extensions.Logging;

namespace KiNexus.Core.Tools;

/// <summary>
/// Gemeinsamer Ablauf für Bild, Video und Szenen aus dem Chat: Chat-KI entladen, Chat sperren, Studio (ComfyUI) rechnen lassen,
/// danach den Grafikspeicher freigeben. Die Ergebnisse kommen zu den Anhängen des Chats, nie in die Galerie.
/// </summary>
public sealed class StudioRunner(IVideoBackend backend, EngineManager engines, AttachmentStore attachments, ILogger<StudioRunner> logger)
{
    public IVideoBackend Backend => backend;

    /// <summary>Null = das Studio ist frei.</summary>
    public string? BusyProblem() => backend.State == VideoBackendState.Busy
        ? "Das Studio rechnet gerade (Bild oder Video). Versuch es, wenn der Auftrag fertig ist."
        : null;

    /// <summary>
    /// Führt einen oder mehrere Aufträge nacheinander aus (z.B. Szenen). Die Chat-KI wird einmal entladen,
    /// der Speicher am Ende einmal freigegeben.
    /// </summary>
    public async Task SessionAsync(string what, IToolHost host, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        host.Report(new ToolStep("hinweis", $"Chat-Modell wird entladen, {what}"));
        await engines.UnloadAsync(ct).ConfigureAwait(false);
        using (engines.Block("Gerade rechnet das Studio für den Chat. Chatten geht wieder, wenn es fertig ist."))
        {
            try
            {
                await work(ct).ConfigureAwait(false);
            }
            finally
            {
                await FreeMemoryAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Liest den Fortschritt, meldet ihn auf der Tool-Karte und gibt das Ende zurück (ImageDone oder VideoDone).</summary>
    public static async Task<VideoProgress> FollowAsync(IAsyncEnumerable<VideoProgress> progresses, IToolHost host, string prefix, CancellationToken ct)
    {
        VideoProgress? done = null;
        await foreach (var progress in progresses.WithCancellation(ct).ConfigureAwait(false))
        {
            switch (progress)
            {
                case VideoStage stage:
                    host.Report(new ToolStep("hinweis", prefix + stage.Text));
                    break;
                case VideoStep step when step.Step == step.TotalSteps:
                    host.Report(new ToolStep("hinweis", string.Create(CultureInfo.InvariantCulture, $"{prefix}{step.TotalSteps} Schritte in {step.ElapsedSeconds:0} s")));
                    break;
                case ImageDone or VideoDone:
                    done = progress;
                    break;
                case VideoFailed failed:
                    throw new InvalidOperationException(failed.Message);
                case VideoCancelled:
                    throw new OperationCanceledException(ct);
            }
        }

        return done ?? throw new InvalidOperationException("Das Studio hat kein Ergebnis geliefert.");
    }

    /// <summary>Bilder in den Chat: kopieren, Rohdatei löschen.</summary>
    public IReadOnlyList<string> StoreImages(long chatId, IReadOnlyList<string> files)
    {
        var stored = files.Select(file => attachments.Store(chatId, file)).ToList();
        foreach (var file in files)
        {
            TryDelete(file);
        }

        return stored;
    }

    /// <summary>Video in den Chat (mit Vorschau und letztem Bild daneben), Rohdateien löschen. Gibt den Pfad zum Video zurück.</summary>
    public string StoreVideo(long chatId, VideoDone done)
    {
        var stored = attachments.StoreVideo(chatId, done.VideoPath, done.ThumbnailPath, done.LastFramePath);
        TryDelete(done.VideoPath);
        if (done.ThumbnailPath is { } thumbnail)
        {
            TryDelete(thumbnail);
        }

        if (done.LastFramePath is { } last)
        {
            TryDelete(last);
        }

        return stored;
    }

    public void TryDelete(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Rohdatei {File} konnte nicht gelöscht werden.", file);
        }
    }

    private async Task FreeMemoryAsync()
    {
        try
        {
            await backend.FreeMemoryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Speicher freigeben nach dem Studio-Auftrag aus dem Chat hat nicht geklappt.");
        }
    }
}
