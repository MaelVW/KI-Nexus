using KiNexus.Core.Hardware;
using KiNexus.Core.Models;

namespace KiNexus.Core.Tests;

public sealed class CompatibilityTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static readonly CpuInfo Cpu = new("Test CPU", 16, HasAvx2: true, HasAvx512: false);

    private static readonly HardwareInfo NvidiaLaptop = new(
        [new GpuInfo("NVIDIA GeForce RTX 5070 Laptop GPU", 0x10DE, 8UL * (ulong)Gb, 16UL * (ulong)Gb, "32.0.15.9201", "a")],
        Cpu, 32UL * (ulong)Gb, new NvidiaInfo("592.01", new Version(13, 1)));

    private static readonly HardwareInfo IntelLaptop = new(
        [new GpuInfo("Intel(R) Arc(TM) 140V GPU", 0x8086, 128 * 1024 * 1024, 16UL * (ulong)Gb, null, "b")],
        Cpu, 16UL * (ulong)Gb, null);

    private static readonly LlamaBuild CudaBuild = new("b11960", GpuBackend.Cuda, "13.4",
        new HashSet<string>(["llama", "qwen3", "gemma4"], StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void SmallKnownModel_IsGreen_WithoutIssues()
    {
        var fit = CompatibilityCheck.Check(new ModelCandidate("qwen3", 3 * Gb), NvidiaLaptop, CudaBuild, 8192);

        Assert.Equal(FitLevel.Green, fit.Level);
        Assert.Empty(fit.Issues);
        Assert.Equal("passt in VRAM", fit.Label);
    }

    [Fact]
    public void UnknownArchitecture_IsBlocked_WithFix()
    {
        var fit = CompatibilityCheck.Check(new ModelCandidate("brandnew9", 3 * Gb), NvidiaLaptop, CudaBuild, 8192);

        Assert.Equal(FitLevel.Red, fit.Level);
        Assert.True(fit.IsBlocked);
        Assert.Equal("Architektur unbekannt", fit.Label);
        Assert.Contains("brandnew9", fit.Explanation, StringComparison.Ordinal);
        Assert.Contains("-Version latest", fit.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownArchitecture_NotCheckedWithoutList()
    {
        var oldBuild = CudaBuild with { Architectures = new HashSet<string>() };

        Assert.Empty(CompatibilityCheck.Check(new ModelCandidate("brandnew9", 3 * Gb), NvidiaLaptop, oldBuild, 8192).Issues);
    }

    [Fact]
    public void VideoModel_IsNoChatModel()
    {
        var fit = CompatibilityCheck.Check(new ModelCandidate("ltxv", 10 * Gb), NvidiaLaptop, CudaBuild, 8192);

        Assert.Equal("kein Chat-Modell", fit.Label);
        Assert.Contains("Studio", fit.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void TooBig_SuggestsSmallerQuant()
    {
        var alternatives = new List<(string, long)> { ("Q8_0", 40 * Gb), ("Q4_K_M", 20 * Gb), ("Q2_K", 12 * Gb) };

        var fit = CompatibilityCheck.Check(new ModelCandidate("qwen3", 40 * Gb), NvidiaLaptop, CudaBuild, 8192, alternatives);

        Assert.Equal(FitLevel.Red, fit.Level);
        Assert.Equal("zu gross", fit.Label);
        Assert.Contains("Q4_K_M", fit.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void TooBigContext_SuggestsSmallerContext()
    {
        // 25 GB Modell: 6.8 GB VRAM + 19.2 GB RAM = 26 GB nutzbar. Mit 131072 Token kommen 6 GB Puffer dazu, mit 8192 passt es.
        var fit = CompatibilityCheck.Check(new ModelCandidate("qwen3", 25 * Gb), NvidiaLaptop, CudaBuild, 131072);

        Assert.Equal(FitLevel.Red, fit.Level);
        Assert.Contains("Token Kontext passt es", fit.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Gated_WithoutToken_IsBlocked()
    {
        var fit = CompatibilityCheck.Check(new ModelCandidate("llama", 3 * Gb, Gated: true, HasToken: false), NvidiaLaptop, CudaBuild, 8192);

        Assert.Equal("gesperrt (Token)", fit.Label);
    }

    [Fact]
    public void Safetensors_AndMissingProjector_AreWarnings()
    {
        var fit = CompatibilityCheck.Check(new ModelCandidate("gemma4", 3 * Gb, IsGguf: false, WantsVision: true), NvidiaLaptop, CudaBuild, 8192);

        Assert.Equal(FitLevel.Yellow, fit.Level);
        Assert.False(fit.IsBlocked);
        Assert.Equal(2, fit.Issues.Count(i => i.Severity == IssueSeverity.Warning));
    }

    [Fact]
    public void IntegratedGpu_UsesRam_AndWarnsAboutWrongBuild()
    {
        var fit = CompatibilityCheck.Check(new ModelCandidate("qwen3", 3 * Gb), IntelLaptop, CudaBuild, 8192);

        Assert.Equal(0, fit.VramBudgetBytes);
        Assert.Contains(fit.Issues, i => i.Short == "falscher Build");
        Assert.Contains(fit.Issues, i => i.Short == "teils im RAM" && i.Detail.Contains("integrierte Grafik", StringComparison.Ordinal));
    }

    [Fact]
    public void MaxFittingContext_FindsLargestThatFits()
    {
        var context = CompatibilityCheck.MaxFittingContext(new ModelCandidate("qwen3", 25 * Gb), NvidiaLaptop);

        Assert.NotNull(context);
        Assert.InRange(context!.Value, CompatibilityCheck.MinUsefulContext, 65536);
        Assert.Null(CompatibilityCheck.MaxFittingContext(new ModelCandidate("qwen3", 60 * Gb), NvidiaLaptop));
    }
}
