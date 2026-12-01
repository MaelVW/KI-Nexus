using KiNexus.Core.Hardware;
using Microsoft.Extensions.Logging.Abstractions;

namespace KiNexus.Core.Tests;

public sealed class HardwareTests
{
    private const ulong Gb = 1024UL * 1024 * 1024;

    private static readonly CpuInfo Cpu = new("Test CPU", 16, HasAvx2: true, HasAvx512: false);

    private static GpuInfo Nvidia(ulong vram = 8 * Gb) => new("NVIDIA GeForce RTX 5060 Laptop GPU", 0x10DE, vram, 15 * Gb, "32.0.15.9201", "0x00000000_0x0000D1B5");

    private static GpuInfo IntelIntegrated() => new("Intel(R) Arc(TM) 140V GPU", 0x8086, 128 * 1024 * 1024, 16 * Gb, "32.0.101.6078", "0x00000000_0x00001111");

    private static GpuInfo AmdDedicated() => new("AMD Radeon RX 7600S", 0x1002, 8 * Gb, 15 * Gb, "31.0.24027.1012", "0x00000000_0x00002222");

    private static GpuInfo BasicRender() => new("Microsoft Basic Render Driver", 0x1414, 0, 16 * Gb, null, "0x00000000_0x00003333");

    [Theory]
    [InlineData("NVIDIA GeForce RTX 5060 Laptop GPU", "RTX 5060")]
    [InlineData("AMD Radeon(TM) 780M Graphics", "Radeon 780M")]
    [InlineData("Intel(R) Arc(TM) 140V GPU", "Arc 140V")]
    [InlineData("Intel(R) Iris(R) Xe Graphics", "Iris Xe")]
    [InlineData("AMD Radeon RX 7600S", "Radeon RX 7600S")]
    public void ShortName_DropsVendorNoise(string name, string expected)
    {
        Assert.Equal(expected, GpuInfo.Shorten(name));
    }

    [Theory]
    [InlineData("32.0.15.9201", "592.01")]
    [InlineData("31.0.15.5222", "552.22")]
    [InlineData("kaputt", "kaputt")]
    public void NvidiaDriverVersion_FromWindowsVersion(string windows, string expected)
    {
        Assert.Equal(expected, GpuInfo.NvidiaDriverVersion(windows));
    }

    [Fact]
    public void Vendor_FromPciId()
    {
        Assert.Equal(GpuVendor.Nvidia, Nvidia().Vendor);
        Assert.Equal(GpuVendor.Intel, IntelIntegrated().Vendor);
        Assert.Equal(GpuVendor.Amd, AmdDedicated().Vendor);
        Assert.Equal(GpuVendor.Microsoft, BasicRender().Vendor);
        Assert.True(IntelIntegrated().IsIntegrated);
        Assert.False(AmdDedicated().IsIntegrated);
    }

    [Fact]
    public void PrimaryGpu_PrefersNvidia_OverIntegrated()
    {
        var info = new HardwareInfo([IntelIntegrated(), Nvidia()], Cpu, 32 * Gb, new NvidiaInfo("592.01", new Version(13, 4)));

        Assert.Equal(GpuVendor.Nvidia, info.PrimaryGpu!.Vendor);
        Assert.Equal(GpuBackend.Cuda, info.RecommendedBackend);
        Assert.Equal("RTX 5060 · 8 GB", info.GpuLabel);
        Assert.Equal(8 * Gb, info.UsableVram);
        Assert.Null(info.NvidiaOnlyReason);
    }

    [Fact]
    public void OldNvidiaDriver_FallsBackToVulkan()
    {
        var info = new HardwareInfo([Nvidia()], Cpu, 32 * Gb, new NvidiaInfo("531.00", new Version(12, 1)));

        Assert.Equal(GpuBackend.Vulkan, info.RecommendedBackend);
        Assert.Contains("zu alt", info.Features()[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void IntelIntegrated_UsesVulkan_AndSharedMemory()
    {
        var info = new HardwareInfo([IntelIntegrated(), BasicRender()], Cpu, 32 * Gb, null);

        Assert.Equal(GpuBackend.Vulkan, info.RecommendedBackend);
        Assert.Equal(0UL, info.UsableVram);
        Assert.Equal("Arc 140V · geteilt", info.GpuLabel);
        Assert.NotNull(info.NvidiaOnlyReason);
        Assert.Contains(info.Features(), f => f.Feature == "Video erzeugen" && f.Level == FeatureLevel.Missing);
    }

    [Fact]
    public void NoRealGpu_UsesCpu()
    {
        var info = new HardwareInfo([BasicRender()], Cpu with { HasAvx2 = false }, 8 * Gb, null);

        Assert.Null(info.PrimaryGpu);
        Assert.Equal(GpuBackend.Cpu, info.RecommendedBackend);
        Assert.Equal("Keine Grafikkarte", info.GpuLabel);
        Assert.Contains("AVX2", info.Features()[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void LlamaBuild_OldFile_IsCuda()
    {
        var build = LlamaBuild.Parse("""{ "version": "b11960", "cuda": "13.4" }""");

        Assert.NotNull(build);
        Assert.Equal(GpuBackend.Cuda, build.Backend);
        Assert.Equal("llama.cpp b11960 (CUDA 13.4)", build.Label);
        Assert.Empty(build.Architectures);
    }

    [Fact]
    public void LlamaBuild_Vulkan_WithArchitectures()
    {
        var build = LlamaBuild.Parse("""{ "version": "b11960", "backend": "vulkan", "architectures": ["llama", "qwen3", "gemma4"] }""");

        Assert.NotNull(build);
        Assert.Equal(GpuBackend.Vulkan, build.Backend);
        Assert.Contains("QWEN3", build.Architectures);
    }

    [Fact]
    public void LlamaBuild_Describe_WarnsOnMismatch()
    {
        var amd = new HardwareInfo([AmdDedicated()], Cpu, 16 * Gb, null);
        var cudaBuild = LlamaBuild.Parse("""{ "version": "b11960", "cuda": "13.4" }""");

        Assert.Contains("passt Vulkan", LlamaBuild.Describe(cudaBuild, amd), StringComparison.Ordinal);
        Assert.Contains("nicht eingerichtet", LlamaBuild.Describe(null, amd), StringComparison.Ordinal);
    }

    [Fact]
    public void SharedGpuSnapshot_ShowsGpuLabel()
    {
        var snapshot = new Resources.ResourceSnapshot(null, null, 10 * Gb, 32 * Gb, 2 * Gb, 16 * Gb);

        Assert.Equal("GPU", snapshot.VramLabel);
        Assert.Equal("2.0 / 16.0 GB", snapshot.VramText);
    }

    [Fact]
    public void Detector_ReadsThisLaptop()
    {
        var info = new HardwareDetector(NullLogger<HardwareDetector>.Instance).Current;

        Assert.True(info.RamTotal > 0);
        Assert.True(info.Cpu.Threads > 0);
        Assert.False(string.IsNullOrWhiteSpace(info.Describe()));
    }
}
