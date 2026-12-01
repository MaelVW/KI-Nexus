using KiNexus.Engines.LlamaCpp;

namespace KiNexus.Engines.Tests;

public sealed class LlamaLoadErrorsTests
{
    [Fact]
    public void UnknownArchitecture_NamesIt()
    {
        var text = LlamaLoadErrors.Explain("llama_model_load: error loading model: error loading model architecture: unknown model architecture: 'brandnew9'");

        Assert.NotNull(text);
        Assert.Contains("„brandnew9“", text, StringComparison.Ordinal);
        Assert.Contains("-Version latest", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ggml_backend_cuda_buffer_type_alloc_buffer: allocating 9000 MiB on device 0: cudaMalloc failed: out of memory", "Zu wenig Speicher")]
    [InlineData("ggml_vulkan: Device memory allocation of size 123 failed. vk::Device::allocateMemory: ErrorOutOfDeviceMemory", "Zu wenig Speicher")]
    [InlineData("gguf_init_from_file_impl: invalid magic characters: 'abcd'", "keine gültige GGUF-Datei")]
    [InlineData("llama_model_load: error loading model: check_tensor_dims: tensor 'blk.0.attn_q.weight' has wrong shape", "passt nicht zu ihrer Architektur")]
    [InlineData("CUDA error: CUDA driver version is insufficient for CUDA runtime version", "Treiber ist zu alt")]
    [InlineData("ggml_vulkan: No devices found.", "keine Grafikkarte für Vulkan")]
    public void KnownErrors_AreExplained(string log, string expected)
    {
        Assert.Contains(expected, LlamaLoadErrors.Explain(log), StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownError_ReturnsNull()
    {
        Assert.Null(LlamaLoadErrors.Explain("main: server is listening on http://127.0.0.1:8090"));
    }
}

public sealed class ConversionErrorTests
{
    [Fact]
    public void LegacyTensorNames_AreExplained()
    {
        Assert.Contains("altes oder ungewöhnliches Format", KiNexus.Engines.HuggingFace.GgufConverter.ExplainFailure("ValueError: Can not map tensor 'h.0.attn.bias'"), StringComparison.Ordinal);
        Assert.Equal("", KiNexus.Engines.HuggingFace.GgufConverter.ExplainFailure("irgendwas"));
    }
}
