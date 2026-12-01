using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace KiNexus.Engines.HuggingFace;

/// <summary>Was ein Zusatz-Download ist (keine Chat-Modelle): Stimmen und Musik für den Mixer.</summary>
public enum HfExtraKind
{
    /// <summary>Piper-Stimme: .onnx und .onnx.json, nach models/voice/piper.</summary>
    PiperVoice,

    /// <summary>ACE-Step-Musikmodell (ganzes Modell, safetensors), nach models/music/diffusion_models.</summary>
    MusicModel,

    /// <summary>ACE-Step-LoRA (kleiner Zusatz für einen Stil), nach models/music/loras.</summary>
    MusicLora,
}

/// <summary>Eine Datei, die an einen festen Ort unter models/ kommt.</summary>
/// <param name="Target">Relativ zu models/, z.B. "voice/piper/de_DE-eva_k-x_low.onnx".</param>
public sealed record HfExtraFile(HfFile File, string Target);

/// <summary>Ein Zusatz zum Herunterladen, z.B. eine Piper-Stimme (zwei Dateien) oder ein LoRA.</summary>
public sealed record HfExtraOption(HfExtraKind Kind, string Label, IReadOnlyList<HfExtraFile> Files)
{
    public long TotalBytes => Files.Sum(f => f.File.Size);

    public string KindText => Kind switch
    {
        HfExtraKind.PiperVoice => "Stimme (Piper)",
        HfExtraKind.MusicModel => "Musikmodell (ACE-Step)",
        _ => "Musik-LoRA (ACE-Step)",
    };
}

/// <summary>
/// Erkennt in einem Repository, was der Mixer nutzen kann (Bauplan Musik und Stimmen, Hugging Face):
/// Piper-Stimmen (jede .onnx mit passender .onnx.json) und ACE-Step-Modelle oder -LoRAs (safetensors).
/// </summary>
public static partial class HfExtras
{
    /// <summary>Darunter ist eine safetensors-Datei ein LoRA, kein ganzes Musikmodell (ACE-Step 1.5 Turbo hat 4.8 GB).</summary>
    public const long LoraMaxBytes = 2L * 1024 * 1024 * 1024;

    public static IReadOnlyList<HfExtraOption> PiperVoices(IReadOnlyList<HfFile> files)
    {
        var configs = files.Where(f => f.Path.EndsWith(".onnx.json", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f.Path[..^".json".Length], StringComparer.OrdinalIgnoreCase);
        return [.. files
            .Where(f => f.Path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) && configs.ContainsKey(f.Path))
            .OrderByDescending(f => f.FileName.StartsWith("de_", StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .Select(onnx => new HfExtraOption(HfExtraKind.PiperVoice, Path.GetFileNameWithoutExtension(onnx.FileName),
            [
                new HfExtraFile(onnx, "voice/piper/" + onnx.FileName),
                new HfExtraFile(configs[onnx.Path], "voice/piper/" + onnx.FileName + ".json"),
            ]))];
    }

    /// <summary>
    /// ACE-Step: grosse safetensors = Modell, kleine (oder mit „lora“/„adapter“ im Namen) = LoRA.
    /// Text-Encoder, VAE und GGUF-Dateien (für andere Programme) fallen weg.
    /// </summary>
    public static IReadOnlyList<HfExtraOption> Music(string repo, IReadOnlyList<HfFile> files)
    {
        var prefix = Slug(repo.Split('/')[^1]);
        var options = new List<HfExtraOption>();
        foreach (var file in files.Where(f => f.Path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)))
        {
            var lower = file.Path.ToLowerInvariant();
            if (lower.Contains("text_encoder", StringComparison.Ordinal) || lower.Contains("vae", StringComparison.Ordinal)
                || lower.Contains("qwen", StringComparison.Ordinal) || lower.Contains("/lm", StringComparison.Ordinal))
            {
                continue;
            }

            var isLora = file.Size < LoraMaxBytes || lower.Contains("lora", StringComparison.Ordinal) || lower.Contains("adapter", StringComparison.Ordinal);
            // Allgemeine Namen wie adapter_model.safetensors bekommen den Namen des Repositorys (und des Unterordners) davor.
            var folder = Path.GetDirectoryName(file.Path)?.Replace('\\', '/') is { Length: > 0 } dir ? "-" + Slug(dir) : "";
            var name = isLora || file.FileName.StartsWith("adapter", StringComparison.OrdinalIgnoreCase)
                ? $"{prefix}{folder}_{file.FileName}"
                : file.FileName;
            options.Add(new HfExtraOption(isLora ? HfExtraKind.MusicLora : HfExtraKind.MusicModel,
                file.Path, [new HfExtraFile(file, (isLora ? "music/loras/" : "music/diffusion_models/") + name)]));
        }

        return [.. options.OrderBy(o => o.Kind).ThenBy(o => o.Label, StringComparer.OrdinalIgnoreCase)];
    }

    public static string Slug(string text)
    {
        var slug = NotWord().Replace(text.ToLowerInvariant(), "-").Trim('-');
        return slug.Length == 0 ? "hf" : slug;
    }

    [GeneratedRegex("[^a-z0-9._]+")]
    private static partial Regex NotWord();
}

/// <summary>
/// Lädt Zusatz-Dateien (Stimmen, Musik) direkt an ihren Ort unter models/. Fortsetzen über .part-Dateien, Prüfsumme (SHA-256) bei LFS-Dateien.
/// </summary>
public sealed class HfExtraDownloader(HuggingFaceClient client)
{
    /// <summary>Fortschritt: geladen, gesamt (Bytes).</summary>
    public async Task DownloadAsync(string repo, HfExtraOption option, string modelsDirectory, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        var total = option.TotalBytes;
        long finished = 0;
        foreach (var item in option.Files)
        {
            var target = Path.GetFullPath(Path.Combine(modelsDirectory, item.Target));
            if (!target.StartsWith(Path.GetFullPath(modelsDirectory), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Ungültiger Zielpfad: {item.Target}");
            }

            if (File.Exists(target) && new FileInfo(target).Length == item.File.Size)
            {
                finished += item.File.Size;
                progress?.Report((finished, total));
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var part = target + ".part";
            var offset = File.Exists(part) ? new FileInfo(part).Length : 0;
            using (var response = await client.OpenFileAsync(repo, item.File.Path, offset, ct).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    offset = new FileInfo(part).Length;
                }
                else
                {
                    if (offset > 0 && response.StatusCode != HttpStatusCode.PartialContent)
                    {
                        offset = 0; // Server kann kein Fortsetzen: von vorne.
                    }

                    await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var output = new FileStream(part, offset > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true);
                    var buffer = new byte[1 << 20];
                    int read;
                    var done = offset;
                    while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        done += read;
                        progress?.Report((finished + done, total));
                    }
                }
            }

            if (item.File.Sha256 is { Length: > 0 } expected)
            {
                await using var check = File.OpenRead(part);
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct).ConfigureAwait(false));
                if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(part);
                    throw new InvalidOperationException($"Prüfsumme von {item.File.FileName} stimmt nicht. Die Datei wurde gelöscht, bitte nochmals laden.");
                }
            }

            File.Move(part, target, overwrite: true);
            finished += item.File.Size;
            progress?.Report((finished, total));
        }
    }
}
