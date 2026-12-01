using System.Globalization;
using KiNexus.Core.Hardware;

namespace KiNexus.Core.Models;

/// <summary>Wie schwer ein Grund wiegt.</summary>
public enum IssueSeverity
{
    /// <summary>Gut zu wissen (z.B. „läuft auf dem Prozessor“).</summary>
    Info,

    /// <summary>Geht, aber mit Einschränkung (langsamer, ohne Bilder, muss umgewandelt werden).</summary>
    Warning,

    /// <summary>Geht so nicht. Die Ampel wird rot.</summary>
    Blocker,
}

/// <summary>Ein Grund, warum ein Modell nicht (gut) passt, mit Lösung.</summary>
/// <param name="Short">Ganz kurz für die Ampel, z.B. "Architektur unbekannt".</param>
/// <param name="Detail">Ein bis zwei Sätze mit Zahlen.</param>
/// <param name="Fix">Was man tun kann. Null = nichts nötig.</param>
public sealed record CompatibilityIssue(IssueSeverity Severity, string Short, string Detail, string? Fix = null)
{
    public string Symbol => Severity switch
    {
        IssueSeverity.Blocker => "✗",
        IssueSeverity.Warning => "!",
        _ => "i",
    };

    public string Text => Fix is null ? Detail : $"{Detail} {Fix}";
}

/// <summary>Was über ein Modell bekannt ist, bevor es geladen wird (aus der GGUF-Datei, von Hugging Face oder aus models/).</summary>
/// <param name="Architecture">general.architecture, z.B. "qwen3". Null = unbekannt.</param>
/// <param name="ModelBytes">Grösse der Modell-Datei(en).</param>
/// <param name="ProjectorBytes">Grösse des Bild-Projektors (mmproj), 0 = keiner.</param>
/// <param name="IsGguf">False = nur safetensors (muss umgewandelt werden).</param>
/// <param name="WantsVision">Das Modell kann Bilder verstehen (Schlagwort oder Architektur), braucht dafür einen Projektor.</param>
/// <param name="Gated">Gesperrtes Repository auf Hugging Face.</param>
/// <param name="HasToken">Ein Hugging-Face-Token ist gespeichert.</param>
/// <param name="SourceArchitecture">Bei safetensors: die Klasse aus config.json, z.B. "Qwen3ForCausalLM".</param>
/// <param name="ConvertSupported">Kennt das Umwandlungs-Skript diese Klasse? Null = unbekannt.</param>
public sealed record ModelCandidate(
    string? Architecture,
    long ModelBytes,
    long ProjectorBytes = 0,
    bool IsGguf = true,
    bool WantsVision = false,
    bool Gated = false,
    bool HasToken = true,
    string? SourceArchitecture = null,
    bool? ConvertSupported = null);

/// <summary>
/// Der Kompatibilitäts-Prüfer (Bauplan K2): ersetzt die reine Grössen-Ampel.
/// Prüft Art, Architektur, Format, Zugang, Projektor, Speicher und Grafikkarte und sagt bei jedem Problem,
/// warum und was man tun kann. Überall gleich: Hugging Face, Create-Hub, neue KI, Feineinstellungen.
/// </summary>
public static class CompatibilityCheck
{
    /// <summary>Unter diesem Kontext lohnt sich ein Chat kaum. Kleinere Vorschläge gibt es nicht.</summary>
    public const int MinUsefulContext = 2048;

    /// <param name="alternatives">Andere Grössen desselben Modells (z.B. Q4_K_M, 3.1 GB), für Vorschläge bei „zu gross“.</param>
    public static FitEstimate Check(ModelCandidate model, HardwareInfo hardware, LlamaBuild? build, int contextLength,
        IReadOnlyList<(string Label, long Bytes)>? alternatives = null)
    {
        var vram = hardware.UsableVram > 0 ? hardware.UsableVram : (ulong?)null;
        var fit = FitEstimator.Estimate(model.ModelBytes, model.ProjectorBytes, contextLength, vram, hardware.RamTotal);
        var issues = new List<CompatibilityIssue>();

        // 1. Art: Bild- und Videomodelle sind keine Chat-Modelle.
        if (ModelKinds.NonTextKind(model.Architecture) is { } kind)
        {
            var studio = model.Architecture is "flux" or "lumina2" or "ltxv"
                ? hardware.HasNvidia ? " Im Studio nutzbar." : " Im Studio nutzbar, aber nur mit NVIDIA-Grafikkarte."
                : "";
            issues.Add(new CompatibilityIssue(IssueSeverity.Blocker, "kein Chat-Modell",
                $"Das ist {kind} (Architektur {model.Architecture}), kein Chat-Modell.{studio}"));
        }

        // 2. Architektur: kennt dieser llama.cpp-Build sie?
        else if (model.IsGguf && model.Architecture is { Length: > 0 } arch && build is { Architectures.Count: > 0 }
                 && !build.Architectures.Contains(arch))
        {
            issues.Add(new CompatibilityIssue(IssueSeverity.Blocker, "Architektur unbekannt",
                $"llama.cpp {build.Version} kennt die Architektur „{arch}“ nicht.",
                "Neueres llama.cpp: .\\scripts\\setup-engines.ps1 -Version latest -Force, oder ein anderes Modell."));
        }

        // 3. Format
        if (!model.IsGguf && model.ConvertSupported == false)
        {
            issues.Add(new CompatibilityIssue(IssueSeverity.Blocker, "nicht umwandelbar",
                $"Das Umwandlungs-Skript von llama.cpp kennt „{model.SourceArchitecture ?? "?"}“ nicht. So lässt sich das Modell nicht nutzen.",
                "Nach einer GGUF-Version suchen (oft von unsloth oder bartowski) oder llama.cpp aktualisieren."));
        }
        else if (!model.IsGguf)
        {
            issues.Add(new CompatibilityIssue(IssueSeverity.Warning, "wird umgewandelt",
                "Hier gibt es nur safetensors (kein GGUF). KI-Nexus lädt das Original und wandelt es in GGUF um.",
                "Braucht die Python-Umgebung vom Training (einmal ca. 2.3 GB) und etwa doppelt so viel Platz wie das Ergebnis."));
        }

        // 4. Zugang
        if (model.Gated && !model.HasToken)
        {
            issues.Add(new CompatibilityIssue(IssueSeverity.Blocker, "gesperrt (Token)",
                "Das Modell ist gesperrt (gated).",
                "Auf huggingface.co den Bedingungen zustimmen, einen Lese-Token erstellen und unten speichern."));
        }

        // 5. Bilder verstehen braucht den Projektor.
        if (model.WantsVision && model.ProjectorBytes == 0)
        {
            issues.Add(new CompatibilityIssue(IssueSeverity.Warning, "ohne Bilder",
                "Das Modell kann Bilder verstehen, aber der Projektor (mmproj) fehlt. Ohne ihn geht nur Text.",
                "Projektor aus dem Original-Repository laden (Hugging Face, Suche nach „mmproj“)."));
        }

        // 6. Speicher
        AddMemoryIssues(issues, fit, model, hardware, contextLength, alternatives);

        // 7. Grafikkarte und Build
        if (hardware.RecommendedBackend == GpuBackend.Cpu)
        {
            issues.Add(new CompatibilityIssue(IssueSeverity.Info, "auf dem Prozessor",
                "Ohne passende Grafikkarte rechnet llama.cpp auf dem Prozessor. Modelle über ca. 4 GB antworten sehr langsam."));
        }
        else if (build is not null && build.Backend != hardware.RecommendedBackend)
        {
            issues.Add(new CompatibilityIssue(IssueSeverity.Warning, "falscher Build",
                $"Eingerichtet ist {build.Label}, für diesen Laptop passt {HardwareInfo.BackendName(hardware.RecommendedBackend)}.",
                "KI-Nexus schliessen und Start-KI-Nexus.bat starten, dann wird der passende Build geladen."));
        }

        var blocker = issues.FirstOrDefault(i => i.Severity == IssueSeverity.Blocker);
        var level = blocker is not null ? FitLevel.Red
            : fit.Level == FitLevel.Green && issues.Any(i => i.Severity == IssueSeverity.Warning) ? FitLevel.Yellow
            : fit.Level;
        return fit with
        {
            Level = level,
            Issues = issues,
            ShortReason = blocker?.Short ?? (level != fit.Level ? issues.First(i => i.Severity == IssueSeverity.Warning).Short : null),
        };
    }

    /// <summary>Der grösste Kontext (in 1024er-Schritten), mit dem das Modell noch in VRAM + RAM passt. Null = auch der kleinste nicht.</summary>
    public static int? MaxFittingContext(ModelCandidate model, HardwareInfo hardware, FitLevel atLeast = FitLevel.Yellow)
    {
        var vram = hardware.UsableVram > 0 ? hardware.UsableVram : (ulong?)null;
        for (var context = 131072; context >= MinUsefulContext; context /= 2)
        {
            if (FitEstimator.Estimate(model.ModelBytes, model.ProjectorBytes, context, vram, hardware.RamTotal).Level <= atLeast)
            {
                return context;
            }
        }

        return null;
    }

    private static void AddMemoryIssues(List<CompatibilityIssue> issues, FitEstimate fit, ModelCandidate model, HardwareInfo hardware,
        int contextLength, IReadOnlyList<(string Label, long Bytes)>? alternatives)
    {
        if (fit.Level == FitLevel.Green)
        {
            return;
        }

        var need = Gb(fit.NeedBytes);
        var vramText = hardware.UsableVram > 0 ? $"{Gb(fit.VramBudgetBytes)} GB VRAM + " : "";
        if (fit.Level == FitLevel.Yellow)
        {
            var where = hardware.PrimaryGpu is { IsIntegrated: true } gpu
                ? $"Die integrierte Grafik ({gpu.ShortName}) rechnet im RAM: Das ist normal, aber langsamer als eine eigene Grafikkarte."
                : "Ein Teil liegt im RAM: Das geht, ist aber langsamer.";
            issues.Add(new CompatibilityIssue(IssueSeverity.Info, "teils im RAM",
                $"Braucht ca. {need} GB, die Grafikkarte hat {Gb(fit.VramBudgetBytes)} GB frei. {where}"));
            return;
        }

        string? fix = null;
        var smaller = alternatives?
            .Where(a => a.Bytes < model.ModelBytes)
            .Select(a => (a.Label, a.Bytes, Fit: FitEstimator.Estimate(a.Bytes, model.ProjectorBytes, contextLength,
                hardware.UsableVram > 0 ? hardware.UsableVram : null, hardware.RamTotal)))
            .Where(a => a.Fit.Level != FitLevel.Red)
            .OrderBy(a => a.Fit.Level)
            .ThenByDescending(a => a.Bytes)
            .FirstOrDefault();
        if (smaller is { Label: { } label })
        {
            fix = $"Kleinere Variante: {label} ({Gb(smaller.Value.Bytes)} GB) passt.";
        }
        else if (MaxFittingContext(model, hardware) is { } context && context < contextLength)
        {
            fix = string.Create(CultureInfo.InvariantCulture, $"Mit {context} statt {contextLength} Token Kontext passt es.");
        }
        else
        {
            fix = "Ein kleineres Modell wählen (weniger Parameter oder eine kleinere Quantisierung wie Q4_K_M).";
        }

        issues.Add(new CompatibilityIssue(IssueSeverity.Blocker, "zu gross",
            $"Braucht ca. {need} GB, nutzbar sind {vramText}{Gb(fit.RamBudgetBytes)} GB RAM.", fix));
    }

    private static string Gb(long bytes) => (bytes / (1024d * 1024 * 1024)).ToString("F1", CultureInfo.InvariantCulture);
}
