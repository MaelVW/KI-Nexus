using KiNexus.Core.Knowledge;
using KiNexus.Core.Ocr;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace KiNexus.Engines.Ocr;

/// <summary>
/// Texterkennung mit Windows.Media.Ocr (in Windows eingebaut, lokal, ohne Download). Deutsch braucht das Sprachpaket
/// (Einstellungen → Zeit und Sprache → Sprache, Deutsch mit „Optische Zeichenerkennung“). PDF-Seiten rendert Windows.Data.Pdf.
/// </summary>
public sealed class WindowsOcrService : IOcrService
{
    /// <summary>Breite, auf die PDF-Seiten gerendert werden (A4 etwa 240 dpi): genug für normale Schrift, nicht zu langsam.</summary>
    public const uint PdfRenderWidth = 2000;

    private readonly Lazy<OcrEngine?> _engine = new(() =>
        OcrEngine.TryCreateFromLanguage(new Language("de-DE")) ?? OcrEngine.TryCreateFromUserProfileLanguages());

    public string? Problem() => _engine.Value is null
        ? "Die Windows-Texterkennung hat keine passende Sprache. Einstellungen → Zeit und Sprache → Sprache: Deutsch mit „Optische Zeichenerkennung“ hinzufügen."
        : null;

    public async Task<string> RecognizeImageAsync(string path, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(ct).ConfigureAwait(false);
        using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(ct).ConfigureAwait(false);
        return await RecognizeStreamAsync(stream, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TextPage>> RecognizePdfAsync(string path, IProgress<string>? progress, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(ct).ConfigureAwait(false);
        var document = await PdfDocument.LoadFromFileAsync(file).AsTask(ct).ConfigureAwait(false);
        var pages = new List<TextPage>();
        for (uint i = 0; i < document.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Texterkennung {Path.GetFileName(path)}: Seite {i + 1} von {document.PageCount}");
            using var page = document.GetPage(i);
            using var image = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(image, new PdfPageRenderOptions { DestinationWidth = PdfRenderWidth }).AsTask(ct).ConfigureAwait(false);
            image.Seek(0);
            var text = await RecognizeStreamAsync(image, ct).ConfigureAwait(false);
            if (text.Length > 0)
            {
                pages.Add(new TextPage((int)i + 1, text));
            }
        }

        return pages;
    }

    private async Task<string> RecognizeStreamAsync(IRandomAccessStream stream, CancellationToken ct)
    {
        var engine = _engine.Value ?? throw new InvalidOperationException(Problem());
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);

        // Zu grosse Bilder verkleinern (die Texterkennung nimmt höchstens MaxImageDimension), zu kleine vergrössern (kleine Schrift).
        var longest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        var scale = longest > OcrEngine.MaxImageDimension ? (double)OcrEngine.MaxImageDimension / longest
            : longest < 1000 ? 2.0 : 1.0;
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale),
            ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct).ConfigureAwait(false);
        var result = await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
        return string.Join('\n', result.Lines.Select(l => l.Text)).Trim();
    }
}
