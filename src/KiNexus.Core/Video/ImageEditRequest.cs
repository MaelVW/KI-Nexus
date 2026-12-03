namespace KiNexus.Core.Video;

public enum ImageEditOperation
{
    RemoveBackground,
    Upscale2x,
    Upscale4x,
    Inpaint,
}

public sealed record ImageEditRequest(
    ImageEditOperation Operation,
    string SourceImage,
    string? Prompt = null,
    string? MaskImage = null,
    int Width = 1024,
    int Height = 1024)
{
    public const string BackgroundRemovalModel = "birefnet.safetensors";
    public const string UpscaleModel = "RealESRGAN_x4.pth";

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

        if (Width is < ImageRequest.MinSize or > ImageRequest.MaxSize || Width % ImageRequest.SizeStep != 0
            || Height is < ImageRequest.MinSize or > ImageRequest.MaxSize || Height % ImageRequest.SizeStep != 0)
        {
            return $"Breite und Höhe müssen durch {ImageRequest.SizeStep} teilbar sein und zwischen {ImageRequest.MinSize} und {ImageRequest.MaxSize} liegen.";
        }

        return null;
    }

    public int UpscaleFactor => Operation switch
    {
        ImageEditOperation.Upscale2x => 2,
        ImageEditOperation.Upscale4x => 4,
        _ => 1,
    };
}
