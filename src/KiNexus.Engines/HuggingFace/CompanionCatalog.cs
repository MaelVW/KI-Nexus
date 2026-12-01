namespace KiNexus.Engines.HuggingFace;

/// <summary>
/// Zusatzdateien, die Bild- und Videomodelle brauchen (Bauplan K4): Text-Encoder und VAE.
/// Lädt man ein Bild- oder Videomodell von Hugging Face, kommen die fehlenden gleich mit (schon vorhandene werden übersprungen).
/// Grössen und Prüfsummen stammen von Hugging Face (dieselben Dateien wie in scripts\setup-video.ps1).
/// </summary>
public static class CompanionCatalog
{
    private const string ImageEncoders = "image/text_encoders";
    private const string ImageVae = "image/vae";
    private const string VideoEncoders = "video/text_encoders";
    private const string VideoVae = "video/vae";

    private static HfCompanion File(string repo, string path, long size, string sha, string target, string description) =>
        new(repo, new HfFile(path, size, sha), target) { Description = description };

    private static readonly HfCompanion Qwen3Encoder4B = File("Comfy-Org/Z-Image-Turbo", "split_files/text_encoders/qwen_3_4b.safetensors",
        8044982048, "6c671498573ac2f7a5501502ccce8d2b08ea6ca2f661c458e708f36b36edfc5a", ImageEncoders, "Text-Encoder Qwen3 4B");

    private static readonly HfCompanion Qwen3Encoder8B = File("Comfy-Org/Flux-2-Klein-9B", "split_files/text_encoders/qwen_3_8b_fp8mixed.safetensors",
        8664848742, "abad16806e0cbabc54e0325d6565847443fe396d5f0be38bb3cd3fe75a1201d6", ImageEncoders, "Text-Encoder Qwen3 8B");

    private static readonly HfCompanion Flux2Vae = File("Comfy-Org/Flux-2-Klein-4B", "split_files/vae/flux2-vae.safetensors",
        336211292, "868fe7b343cc8f3a19dbcfcafbc3d5f888802be3f89bd81b65b3621a066ce8f3", ImageVae, "VAE FLUX.2");

    private static readonly HfCompanion ZImageVae = File("Comfy-Org/Z-Image-Turbo", "split_files/vae/ae.safetensors",
        335304388, "afc8e28272cd15db3919bacdb6918ce9c1ed22e96cb12c4d5ed0fba823529e38", ImageVae, "VAE Z-Image");

    private static readonly HfCompanion GemmaEncoder = File("unsloth/gemma-3-12b-it-qat-GGUF", "gemma-3-12b-it-qat-UD-Q4_K_XL.gguf",
        7432229248, "da98f81c86916ed1c76b3eeda56b25cb7b8352b01093e2edb8028110fe2cb53b", VideoEncoders, "Text-Encoder Gemma 3 12B");

    private static IReadOnlyList<HfCompanion> Ltx(string variant, string connectorsSha, string videoVaeSha, string audioVaeSha) =>
    [
        GemmaEncoder,
        File("unsloth/LTX-2.3-GGUF", $"text_encoders/ltx-2.3-22b-{variant}_embeddings_connectors.safetensors", 2312144712, connectorsSha,
            VideoEncoders, $"Text-Projektion LTX ({variant})"),
        File("unsloth/LTX-2.3-GGUF", $"vae/ltx-2.3-22b-{variant}_video_vae.safetensors", 1452256522, videoVaeSha, VideoVae, $"Video-VAE LTX ({variant})"),
        File("unsloth/LTX-2.3-GGUF", $"vae/ltx-2.3-22b-{variant}_audio_vae.safetensors", 364853140, audioVaeSha, VideoVae, $"Audio-VAE LTX ({variant})"),
    ];

    /// <summary>
    /// Welche Zusatzdateien braucht dieses Modell? Erkannt am Repository und Dateinamen (vor dem Download gibt es nichts anderes).
    /// Leer = keine bekannten (z.B. ein Chat-Modell).
    /// </summary>
    public static IReadOnlyList<HfCompanion> For(string repo, string fileName, bool isImageModel, bool isLtxVideo)
    {
        var name = (repo + "/" + fileName).ToLowerInvariant();
        if (isLtxVideo)
        {
            return name.Contains("dev", StringComparison.Ordinal) && !name.Contains("distilled", StringComparison.Ordinal)
                ? Ltx("dev", "a5c5148788d8d9d5d1e650e4cbf3502a46a2f7f975ce70c59082732c8905a8ae",
                    "8732bb70cf4343541815f45c9f90f5ff0519d679bd63483afc27bf79a08d3f4e", "d7711812d9387ce940c2cd5d65a4f5a1e57bf6087cf618d89b56dd3c722c4dea")
                : Ltx("distilled", "c61cbb396e2a8175d8b2da51f0fdac885a4ccd22c9f64dafa5aa2c455dc8a507",
                    "e68d6d8f8a42942ac9b862cc315beb3bc30805a8876c7ad63ba5bf7a2b8e168a", "3cd6a6eb8cb28f5ecc12f1f3126952b2a3d2b0b42ad3270e63cefafafe0d9b57");
        }

        if (!isImageModel)
        {
            return [];
        }

        if (name.Contains("z-image", StringComparison.Ordinal) || name.Contains("z_image", StringComparison.Ordinal))
        {
            return [Qwen3Encoder4B, ZImageVae];
        }

        return name.Contains("9b", StringComparison.Ordinal) ? [Qwen3Encoder8B, Flux2Vae] : [Qwen3Encoder4B, Flux2Vae];
    }

    /// <summary>Nur die, die unter models/ noch fehlen.</summary>
    public static IReadOnlyList<HfCompanion> Missing(IEnumerable<HfCompanion> companions, string modelsDirectory) =>
        [.. companions.Where(c => c.TargetFolder is null || !System.IO.File.Exists(Path.Combine(modelsDirectory, c.TargetFolder, c.File.FileName)))];
}
