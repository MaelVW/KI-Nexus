using KiNexus.Core.Knowledge;

namespace KiNexus.Core.Ocr;

/// <summary>
/// Texterkennung (Bauplan N5): Text aus Bildern und gescannten PDFs. Stufe 1: die eingebaute Windows-Texterkennung
/// (Windows.Media.Ocr, ohne Download). Stufe 2 (genau, Handschrift, Tabellen) mit einem OCR-Modell über llama.cpp ist noch offen.
/// </summary>
public interface IOcrService
{
    /// <summary>Was fehlt (z.B. kein Sprachpaket), oder null.</summary>
    string? Problem();

    /// <summary>Text eines Bilds (png, jpg, bmp, gif, tif), Zeile für Zeile.</summary>
    Task<string> RecognizeImageAsync(string path, CancellationToken ct);

    /// <summary>Text jeder Seite eines PDFs (Seiten als Bild gerendert, dann erkannt). Seiten ohne Text fehlen.</summary>
    Task<IReadOnlyList<TextPage>> RecognizePdfAsync(string path, IProgress<string>? progress, CancellationToken ct);
}

public static class OcrFiles
{
    public static readonly IReadOnlySet<string> ImageExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path));

    public static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
}
