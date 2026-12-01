using System.Text.RegularExpressions;

namespace KiNexus.Engines.LlamaCpp;

/// <summary>
/// Übersetzt die häufigsten Fehler von llama-server beim Laden in klare Sätze mit Lösung (Bauplan K2).
/// Statt „llama-server ist beim Laden abgestürzt“ steht dann z.B. „llama.cpp kennt die Architektur ‚xyz‘ nicht“.
/// </summary>
public static partial class LlamaLoadErrors
{
    /// <summary>Erklärung für das Log von llama-server. Null = kein bekanntes Muster.</summary>
    public static string? Explain(string log)
    {
        if (UnknownArchitecture().Match(log) is { Success: true } arch)
        {
            return $"llama.cpp kennt die Architektur „{arch.Groups[1].Value}“ nicht. Das Modell ist neuer als dieser llama.cpp-Build. "
                + "Lösung: .\\scripts\\setup-engines.ps1 -Version latest -Force (neuestes llama.cpp) oder ein anderes Modell.";
        }

        if (Contains(log, "CUDA driver version is insufficient") || Contains(log, "cudaErrorInsufficientDriver"))
        {
            return "Der NVIDIA-Treiber ist zu alt für diesen llama.cpp-Build. Lösung: Treiber aktualisieren (nvidia.com/drivers) "
                + "oder KI-Nexus neu starten, dann wird ein passender Build (CUDA 12.4 oder Vulkan) geladen.";
        }

        if (Contains(log, "out of memory") || Contains(log, "ErrorOutOfDeviceMemory") || Contains(log, "failed to allocate")
            || Contains(log, "cudaMalloc failed"))
        {
            return "Zu wenig Speicher auf der Grafikkarte oder im RAM. Lösung: in den Feineinstellungen eine kleinere Kontextlänge wählen, "
                + "andere Programme schliessen oder eine kleinere Variante des Modells (z.B. Q4_K_M) nehmen.";
        }

        if (Contains(log, "invalid magic") || Contains(log, "failed to read magic") || Contains(log, "not a GGUF"))
        {
            return "Die Datei ist keine gültige GGUF-Datei oder unvollständig (Download abgebrochen?). Lösung: im Create-Hub neu herunterladen.";
        }

        if (Contains(log, "wrong shape") || Contains(log, "missing tensor") || Contains(log, "wrong number of tensors"))
        {
            return "Die Datei passt nicht zu ihrer Architektur (unvollständig, beschädigt oder für ein anderes Programm gemacht). "
                + "Lösung: das Modell neu herunterladen oder eine andere Quelle (z.B. von unsloth oder bartowski) nehmen.";
        }

        if (Contains(log, "mmproj") && (Contains(log, "failed to load") || Contains(log, "unsupported")))
        {
            return "Der Bild-Projektor (mmproj) passt nicht zum Modell. Lösung: den Projektor aus demselben Repository wie das Modell laden "
                + "oder die KI ohne Bilder verwenden.";
        }

        if (Contains(log, "ggml_vulkan: No devices found") || Contains(log, "no usable GPU found"))
        {
            return "llama.cpp findet keine Grafikkarte für Vulkan. Lösung: Grafiktreiber aktualisieren. Ohne Grafikkarte: "
                + ".\\scripts\\setup-engines.ps1 -Backend cpu -Force.";
        }

        return null;
    }

    private static bool Contains(string log, string text) => log.Contains(text, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"unknown model architecture:\s*'([^']+)'", RegexOptions.IgnoreCase)]
    private static partial Regex UnknownArchitecture();
}
