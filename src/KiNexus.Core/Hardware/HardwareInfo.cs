using System.Globalization;
using System.Text.RegularExpressions;

namespace KiNexus.Core.Hardware;

/// <summary>Hersteller einer Grafikkarte, erkannt an der PCI-Hersteller-Nummer.</summary>
public enum GpuVendor
{
    Other,
    Nvidia,
    Amd,
    Intel,

    /// <summary>„Microsoft Basic Render Driver“: kein echter Treiber, rechnet auf dem Prozessor.</summary>
    Microsoft,
}

/// <summary>Womit llama.cpp auf diesem Laptop rechnet.</summary>
public enum GpuBackend
{
    /// <summary>NVIDIA mit CUDA (am schnellsten).</summary>
    Cuda,

    /// <summary>AMD und Intel (und NVIDIA ohne passenden Treiber) über Vulkan.</summary>
    Vulkan,

    /// <summary>Keine brauchbare Grafikkarte: alles auf dem Prozessor.</summary>
    Cpu,
}

/// <summary>Eine Grafikkarte, wie Windows (DXGI) sie meldet.</summary>
/// <param name="Name">z.B. "NVIDIA GeForce RTX 5060 Laptop GPU".</param>
/// <param name="VendorId">PCI-Hersteller-Nummer, z.B. 0x10DE für NVIDIA.</param>
/// <param name="DedicatedVram">Eigener Grafikspeicher in Bytes. Bei integrierten Karten klein (z.B. 512 MB).</param>
/// <param name="SharedMemory">Teil des RAM, den die Karte mitbenutzen darf.</param>
/// <param name="DriverVersion">Windows-Treiberversion, z.B. "32.0.15.9201". Null = unbekannt.</param>
/// <param name="Luid">Kennung der Karte für die Windows-Leistungsindikatoren, z.B. "0x00000000_0x0001A2B3".</param>
public sealed partial record GpuInfo(string Name, int VendorId, ulong DedicatedVram, ulong SharedMemory, string? DriverVersion, string Luid)
{
    /// <summary>Unter dieser Grösse an eigenem Speicher gilt eine Karte als integriert (im Prozessor).</summary>
    public const ulong IntegratedThreshold = 1024UL * 1024 * 1024;

    public GpuVendor Vendor => VendorId switch
    {
        0x10DE => GpuVendor.Nvidia,
        0x1002 or 0x1022 => GpuVendor.Amd,
        0x8086 => GpuVendor.Intel,
        0x1414 => GpuVendor.Microsoft,
        _ => GpuVendor.Other,
    };

    /// <summary>Integrierte Grafik (Intel Iris/Arc im Prozessor, AMD Radeon 780M usw.) teilt sich den RAM.</summary>
    public bool IsIntegrated => Vendor != GpuVendor.Nvidia && DedicatedVram < IntegratedThreshold;

    /// <summary>Kurzer Name für die Kopfleiste, z.B. "RTX 5060 Laptop", "Radeon 780M", "Arc 140V".</summary>
    public string ShortName => Shorten(Name);

    public string VendorName => Vendor switch
    {
        GpuVendor.Nvidia => "NVIDIA",
        GpuVendor.Amd => "AMD",
        GpuVendor.Intel => "Intel",
        GpuVendor.Microsoft => "Microsoft",
        _ => "Unbekannt",
    };

    /// <summary>
    /// Treiberversion so, wie der Hersteller sie nennt. NVIDIA: "32.0.15.9201" → "592.01" (letzte 5 Ziffern).
    /// Andere: die Windows-Version unverändert.
    /// </summary>
    public string? VendorDriverVersion => DriverVersion is { } version && Vendor == GpuVendor.Nvidia ? NvidiaDriverVersion(version) : DriverVersion;

    internal static string? NvidiaDriverVersion(string windowsVersion)
    {
        var parts = windowsVersion.Split('.');
        if (parts.Length != 4)
        {
            return windowsVersion;
        }

        var digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5)
        {
            return windowsVersion;
        }

        var last = digits[^5..];
        return string.Create(CultureInfo.InvariantCulture, $"{int.Parse(last[..3], CultureInfo.InvariantCulture)}.{last[3..]}");
    }

    internal static string Shorten(string name)
    {
        var shortName = name;
        foreach (var noise in NoiseWords)
        {
            shortName = shortName.Replace(noise, " ", StringComparison.OrdinalIgnoreCase);
        }

        shortName = Spaces().Replace(shortName, " ").Trim();
        return shortName.Length == 0 ? name : shortName;
    }

    private static readonly string[] NoiseWords =
    [
        "NVIDIA", "GeForce", "AMD", "(R)", "(TM)", "®", "™", "Intel", "Graphics", "Laptop GPU", "GPU", "Microsoft",
    ];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>Der Prozessor. Wichtig, wenn ein Modell (teilweise) auf dem Prozessor rechnet.</summary>
/// <param name="Name">z.B. "AMD Ryzen 7 8845HS w/ Radeon 780M Graphics".</param>
/// <param name="Threads">Logische Kerne.</param>
/// <param name="HasAvx2">AVX2: ohne läuft llama.cpp auf dem Prozessor sehr langsam.</param>
/// <param name="HasAvx512">AVX-512: etwas schneller auf dem Prozessor.</param>
public sealed record CpuInfo(string Name, int Threads, bool HasAvx2, bool HasAvx512);

/// <summary>NVIDIA-spezifische Angaben aus NVML (nur wenn eine NVIDIA-Karte da ist).</summary>
/// <param name="DriverVersion">z.B. "592.01".</param>
/// <param name="CudaVersion">Höchste CUDA-Version, die der Treiber kann, z.B. 13.4.</param>
public sealed record NvidiaInfo(string? DriverVersion, Version? CudaVersion);

/// <summary>
/// Alles, was KI-Nexus über den Laptop wissen muss: Grafikkarte(n), Prozessor, RAM.
/// Daraus folgen der passende llama.cpp-Build (CUDA, Vulkan, CPU) und was in der App geht.
/// </summary>
public sealed record HardwareInfo(IReadOnlyList<GpuInfo> Gpus, CpuInfo Cpu, ulong RamTotal, NvidiaInfo? Nvidia)
{
    /// <summary>CUDA 13.4 (der Standard-Build) braucht einen Treiber, der mindestens CUDA 13.0 kann.</summary>
    public static readonly Version MinCuda13 = new(13, 0);

    /// <summary>
    /// Die Karte, mit der gerechnet wird: zuerst NVIDIA, sonst die mit dem meisten eigenen Speicher.
    /// Der „Microsoft Basic Render Driver“ zählt nie. Null = keine echte Grafikkarte.
    /// </summary>
    public GpuInfo? PrimaryGpu =>
        Gpus.Where(g => g.Vendor != GpuVendor.Microsoft)
            .OrderByDescending(g => g.Vendor == GpuVendor.Nvidia)
            .ThenByDescending(g => g.DedicatedVram)
            .FirstOrDefault();

    public bool HasNvidia => PrimaryGpu?.Vendor == GpuVendor.Nvidia;

    /// <summary>Der passende llama.cpp-Build für diesen Laptop.</summary>
    public GpuBackend RecommendedBackend => PrimaryGpu switch
    {
        null => GpuBackend.Cpu,
        { Vendor: GpuVendor.Nvidia } when Nvidia?.CudaVersion is not { } cuda || cuda >= MinCuda13 => GpuBackend.Cuda,
        { Vendor: GpuVendor.Nvidia } => GpuBackend.Vulkan,
        { Vendor: GpuVendor.Amd or GpuVendor.Intel } => GpuBackend.Vulkan,
        _ => GpuBackend.Cpu,
    };

    /// <summary>
    /// Speicher, den die Grafikkarte für ein Modell nutzen kann. Integrierte Karten haben keinen eigenen:
    /// Sie rechnen im RAM, darum zählt dort 0 (das Modell liegt sowieso im RAM).
    /// </summary>
    public ulong UsableVram => PrimaryGpu is { IsIntegrated: false } gpu ? gpu.DedicatedVram : 0;

    /// <summary>Kopfleiste: "RTX 5060 Laptop · 8 GB" oder "Radeon 780M · geteilt" oder "Keine Grafikkarte".</summary>
    public string GpuLabel => PrimaryGpu switch
    {
        null => "Keine Grafikkarte",
        { IsIntegrated: true } gpu => $"{gpu.ShortName} · geteilt",
        var gpu => string.Create(CultureInfo.InvariantCulture, $"{gpu.ShortName} · {Math.Round(gpu.DedicatedVram / (1024d * 1024 * 1024)):F0} GB"),
    };

    /// <summary>Warum Video, Bild und Training nicht gehen (oder null, wenn sie gehen).</summary>
    public string? NvidiaOnlyReason => HasNvidia
        ? null
        : $"Braucht eine NVIDIA-Grafikkarte (PyTorch mit CUDA). Gefunden: {PrimaryGpu?.Name ?? "keine Grafikkarte"}.";

    /// <summary>Mehrzeiliger Text für Tooltip und Einstellungen.</summary>
    public string Describe()
    {
        var lines = new List<string>();
        if (Gpus.Count == 0)
        {
            lines.Add("Grafikkarte: keine gefunden");
        }

        foreach (var gpu in Gpus.Where(g => g.Vendor != GpuVendor.Microsoft))
        {
            var memory = gpu.IsIntegrated
                ? string.Create(CultureInfo.InvariantCulture, $"integriert, teilt den RAM (bis {Gb(gpu.SharedMemory):F1} GB)")
                : string.Create(CultureInfo.InvariantCulture, $"{Gb(gpu.DedicatedVram):F1} GB VRAM");
            var driver = gpu.VendorDriverVersion is { } version ? $", Treiber {version}" : "";
            lines.Add($"Grafikkarte: {gpu.Name} ({gpu.VendorName}, {memory}{driver})");
        }

        if (Nvidia?.CudaVersion is { } cuda)
        {
            lines.Add($"CUDA (Treiber): {cuda.ToString(2)}");
        }

        lines.Add(string.Create(CultureInfo.InvariantCulture, $"Prozessor: {Cpu.Name} ({Cpu.Threads} Threads{(Cpu.HasAvx512 ? ", AVX-512" : Cpu.HasAvx2 ? ", AVX2" : ", ohne AVX2")})"));
        lines.Add(string.Create(CultureInfo.InvariantCulture, $"Arbeitsspeicher: {Gb(RamTotal):F1} GB"));
        lines.Add($"Passender llama.cpp-Build: {BackendName(RecommendedBackend)}");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Was in KI-Nexus auf diesem Laptop geht, je mit Begründung (Einstellungen → Dein Laptop).</summary>
    public IReadOnlyList<FeatureSupport> Features()
    {
        var gpu = PrimaryGpu;
        var chat = RecommendedBackend switch
        {
            GpuBackend.Cuda => new FeatureSupport("Chat", FeatureLevel.Good, $"Auf der Grafikkarte mit CUDA ({gpu!.ShortName})."),
            GpuBackend.Vulkan when gpu!.IsIntegrated => new FeatureSupport("Chat", FeatureLevel.Limited,
                $"Auf der integrierten Grafik ({gpu.ShortName}) mit Vulkan. Sie teilt den RAM: kleine Modelle (bis ca. 8B) laufen gut."),
            GpuBackend.Vulkan when gpu!.Vendor == GpuVendor.Nvidia => new FeatureSupport("Chat", FeatureLevel.Limited,
                $"NVIDIA-Treiber ist zu alt für CUDA 13 (kann CUDA {Nvidia?.CudaVersion?.ToString(2) ?? "?"}). Läuft mit Vulkan, etwas langsamer. Treiber aktualisieren hilft."),
            GpuBackend.Vulkan => new FeatureSupport("Chat", FeatureLevel.Good, $"Auf der Grafikkarte mit Vulkan ({gpu!.ShortName})."),
            _ => new FeatureSupport("Chat", FeatureLevel.Limited, "Ohne Grafikkarte auf dem Prozessor. Geht, aber langsam: kleine Modelle (1–4B) wählen."),
        };
        if (!Cpu.HasAvx2 && RecommendedBackend == GpuBackend.Cpu)
        {
            chat = chat with { Detail = chat.Detail + " Der Prozessor kann kein AVX2, dadurch noch langsamer." };
        }

        var nvidiaOnly = NvidiaOnlyReason;
        FeatureSupport NvidiaFeature(string name, string goodText) => nvidiaOnly is null
            ? new FeatureSupport(name, FeatureLevel.Good, goodText)
            : new FeatureSupport(name, FeatureLevel.Missing, nvidiaOnly);

        return
        [
            chat,
            new FeatureSupport("Bilder verstehen", chat.Level, "Wie Chat, mit einem Modell, das Bilder versteht (mit Projektor)."),
            NvidiaFeature("Bild erzeugen", "FLUX.2 klein und Z-Image über ComfyUI."),
            NvidiaFeature("Video erzeugen", "LTX-2.3 über ComfyUI. Braucht viel RAM (32 GB empfohlen)."),
            NvidiaFeature("Training", "LoRA mit PyTorch und CUDA (Modelle bis 5B)."),
            new FeatureSupport("Open WebUI", FeatureLevel.Good, "Läuft im Browser, nutzt dieselbe Engine wie der Chat."),
        ];
    }

    public static string BackendName(GpuBackend backend) => backend switch
    {
        GpuBackend.Cuda => "CUDA (NVIDIA)",
        GpuBackend.Vulkan => "Vulkan (AMD, Intel)",
        _ => "CPU (ohne Grafikkarte)",
    };

    private static double Gb(ulong bytes) => bytes / (1024d * 1024 * 1024);
}

/// <summary>Wie gut eine Funktion auf diesem Laptop geht.</summary>
public enum FeatureLevel
{
    Good,
    Limited,
    Missing,
}

/// <summary>Eine Funktion von KI-Nexus und ob sie auf diesem Laptop geht, mit Grund.</summary>
public sealed record FeatureSupport(string Feature, FeatureLevel Level, string Detail)
{
    public string Symbol => Level switch
    {
        FeatureLevel.Good => "✓",
        FeatureLevel.Limited => "◐",
        _ => "✗",
    };
}
