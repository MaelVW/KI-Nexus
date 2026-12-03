namespace KiNexus.Core.Settings;

/// <summary>Training → „Mit KI erzeugen“ (Bauplan N6): zuletzt benutzte Einstellungen des Generators.</summary>
public sealed class TrainingSettings
{
    public string? GeneratorKiId { get; set; }

    public int GeneratorCount { get; set; } = 20;

    public string GeneratorStyle { get; set; } = "Deutsch, natürlich";
}
