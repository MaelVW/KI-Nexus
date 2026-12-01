using System.Text.Json;

namespace KiNexus.Core.Hardware;

/// <summary>
/// Der eingerichtete llama.cpp-Build, gelesen aus <c>engines\llama.cpp\version.json</c> (schreibt <c>scripts\setup-engines.ps1</c>).
/// </summary>
/// <param name="Version">z.B. "b11960".</param>
/// <param name="Backend">CUDA, Vulkan oder CPU.</param>
/// <param name="Cuda">CUDA-Version des Builds (nur bei CUDA), z.B. "13.4".</param>
/// <param name="Architectures">Modell-Architekturen, die dieser Build kennt (aus der Datei, leer = unbekannt).</param>
public sealed record LlamaBuild(string Version, GpuBackend Backend, string? Cuda, IReadOnlySet<string> Architectures)
{
    public string Label => Backend switch
    {
        GpuBackend.Cuda => $"llama.cpp {Version} (CUDA {Cuda})",
        GpuBackend.Vulkan => $"llama.cpp {Version} (Vulkan)",
        _ => $"llama.cpp {Version} (CPU)",
    };

    /// <summary>Liest version.json. Null = llama.cpp ist nicht eingerichtet oder die Datei ist kaputt.</summary>
    public static LlamaBuild? Read(string enginesDirectory)
    {
        var file = Path.Combine(enginesDirectory, "llama.cpp", "version.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return Parse(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static LlamaBuild? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var version = Text(root, "version") ?? "?";
            var cuda = Text(root, "cuda");

            // Ältere Dateien (vor K1) kennen "backend" nicht: Sie hatten immer CUDA.
            var backend = Text(root, "backend")?.ToLowerInvariant() switch
            {
                "vulkan" => GpuBackend.Vulkan,
                "cpu" => GpuBackend.Cpu,
                "cuda" => GpuBackend.Cuda,
                _ => cuda is null ? GpuBackend.Cpu : GpuBackend.Cuda,
            };

            var architectures = root.TryGetProperty("architectures", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return new LlamaBuild(version, backend, backend == GpuBackend.Cuda ? cuda : null, architectures);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Für die Einstellungen: welcher Build da ist und ob er zum Laptop passt.</summary>
    public static string Describe(LlamaBuild? build, HardwareInfo hardware)
    {
        if (build is null)
        {
            return "llama.cpp ist noch nicht eingerichtet. Start-KI-Nexus.bat lädt es beim nächsten Start (Fehlercodes KN-300 bis KN-303).";
        }

        var recommended = hardware.RecommendedBackend;
        return build.Backend == recommended
            ? $"{build.Label} – passt zu deinem Laptop."
            : $"{build.Label} – für deinen Laptop passt {HardwareInfo.BackendName(recommended)}. "
              + "KI-Nexus schliessen und Start-KI-Nexus.bat starten, dann wird der passende Build geladen.";
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
