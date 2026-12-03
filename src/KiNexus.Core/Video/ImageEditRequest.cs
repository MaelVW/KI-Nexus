namespace KiNexus.Core.Video;

public enum ImageEditOperation
{
    RemoveBackground,
    Upscale2x,
    Upscale4x,
    Inpaint,

    /// <summary>3D-Modell (.glb) aus dem Bild (Hunyuan3D-2mini).</summary>
    To3D,
}

public sealed record ImageEditRequest(
    ImageEditOperation Operation,
    string SourceImage,
    string? Prompt = null,
    string? MaskImage = null,
    int Width = 1024,
    int Height = 1024)
{
    /// <summary>3D aus mehreren Ansichten: links, hinten, rechts (je null = fehlt). Das Ausgangsbild ist „vorne“.</summary>
    public IReadOnlyList<string?> Views3D { get; init; } = [];

    public bool HasViews3D => Operation == ImageEditOperation.To3D && Views3D.Any(v => v is not null);

    /// <summary>Hunyuan3D-2mv: wie das Mini-Modell, nimmt aber bis zu vier Ansichten.</summary>
    public const string Model3DMulti = "hunyuan3d-dit-v2-mv.safetensors";

    public const string BackgroundRemovalModel = "birefnet.safetensors";
    public const string UpscaleModel = "RealESRGAN_x4.pth";
    public const string Model3D = "hunyuan3d-dit-v2-mini.safetensors";

    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(SourceImage) || !File.Exists(SourceImage))
        {
            return "Das Ausgangsbild gibt es nicht mehr.";
        }

        if (!VideoRequest.ImageExtensions.Contains(Path.GetExtension(SourceImage).ToLowerInvariant()))
        {
            return "Das Ausgangsbild muss PNG, JPG, WEBP oder BMP sein.";
        }

        if (!Enum.IsDefined(Operation))
        {
            return "Unbekannte Bildbearbeitung.";
        }

        if (Views3D.FirstOrDefault(v => v is not null && (!File.Exists(v) || !VideoRequest.ImageExtensions.Contains(Path.GetExtension(v).ToLowerInvariant()))) is { } badView)
        {
            return $"Die Ansicht „{Path.GetFileName(badView)}“ fehlt oder ist kein Bild (PNG, JPG, WEBP, BMP).";
        }

        if (Operation != ImageEditOperation.Inpaint)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(Prompt))
        {
            return "Beschreib, was in den markierten Stellen erscheinen soll.";
        }

        if (MaskImage is null || !File.Exists(MaskImage))
        {
            return "Für das Ersetzen von Stellen fehlt die gemalte Maske.";
        }

        if (!Path.GetExtension(MaskImage).Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            return "Die gemalte Maske muss eine PNG-Datei sein.";
        }

        if (Width < 64 || Height < 64)
        {
            return "Das Ausgangsbild ist zu klein (mindestens 64×64 Pixel).";
        }

        return null;
    }

    /// <summary>
    /// In dieser Grösse rechnet das Bildmodell beim Ersetzen (Width/Height sind die Originalmasse).
    /// Gleiches Seitenverhältnis, lange Seite höchstens <see cref="ImageRequest.MaxSize"/>, beide Seiten durch
    /// <see cref="ImageRequest.SizeStep"/> teilbar und mindestens <see cref="ImageRequest.MinSize"/>.
    /// Das Ergebnis wird danach wieder auf die Originalgrösse gebracht und nur unter der Maske eingesetzt.
    /// </summary>
    public (int Width, int Height) WorkSize => FitSize(Width, Height);

    public static (int Width, int Height) FitSize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var scale = Math.Min(1.0, ImageRequest.MaxSize / (double)Math.Max(width, height));
        scale = Math.Max(scale, ImageRequest.MinSize / (double)Math.Min(width, height));
        return (Snap(width * scale), Snap(height * scale));

        static int Snap(double size) => Math.Clamp((int)Math.Round(size / ImageRequest.SizeStep) * ImageRequest.SizeStep, ImageRequest.MinSize, ImageRequest.MaxSize);
    }

    public int UpscaleFactor => Operation switch
    {
        ImageEditOperation.Upscale2x => 2,
        ImageEditOperation.Upscale4x => 4,
        _ => 1,
    };
}
