using System.Text.Json.Nodes;
using KiNexus.Core.Chats;
using KiNexus.Core.Kis;
using KiNexus.Core.Tests;
using KiNexus.Core.Tools;
using KiNexus.Core.Video;
using KiNexus.Engines.Video;

namespace KiNexus.Engines.Tests;

/// <summary>Bauplan Module N3: Bildbearbeitung (Hintergrund, Hochskalieren, Stellen ersetzen).</summary>
public sealed class ImageEditTests
{
    private static JsonObject Node(JsonObject workflow, string title) => workflow[ComfyWorkflowBuilder.NodeId(workflow, title)]!.AsObject();

    private static JsonObject Inputs(JsonObject workflow, string title) => Node(workflow, title)["inputs"]!.AsObject();

    private static string Link(JsonObject inputs, string name) => inputs[name]!.AsArray()[0]!.GetValue<string>();

    private static void AssertAllLinksExist(JsonObject workflow)
    {
        foreach (var (_, node) in workflow)
        {
            foreach (var (_, value) in node!["inputs"]!.AsObject())
            {
                if (value is JsonArray { Count: 2 } link && link[0] is JsonValue id && id.TryGetValue<string>(out var target))
                {
                    Assert.True(workflow.ContainsKey(target), $"Verbindung zu Knoten {target} fehlt.");
                }
            }
        }
    }

    [Fact]
    public void BackgroundRemoval_UsesBuiltInNodesAndKeepsAlpha()
    {
        var workflow = ComfyWorkflowBuilder.BuildBackgroundRemoval("x_quelle.png", "bilder/bearbeitet_1");

        Assert.Equal("LoadBackgroundRemovalModel", Node(workflow, "KN_BackgroundModel")["class_type"]!.GetValue<string>());
        Assert.Equal(ImageEditRequest.BackgroundRemovalModel, Inputs(workflow, "KN_BackgroundModel")["bg_removal_name"]!.GetValue<string>());
        Assert.Equal("x_quelle.png", Inputs(workflow, "KN_Source")["image"]!.GetValue<string>());
        // Maske umkehren, weil JoinImageWithAlpha „1 = durchsichtig“ erwartet, BiRefNet aber „1 = Vordergrund“ liefert.
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_InvertMask"), Link(Inputs(workflow, "KN_JoinAlpha"), "alpha"));
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_JoinAlpha"), Link(Inputs(workflow, "KN_Save"), "images"));
        Assert.Equal("bilder/bearbeitet_1", Inputs(workflow, "KN_Save")["filename_prefix"]!.GetValue<string>());
        Assert.DoesNotContain(workflow, n => n.Value!["class_type"]!.GetValue<string>().StartsWith("KiNexus", StringComparison.Ordinal));
        AssertAllLinksExist(workflow);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(2, true)]
    public void Upscale_FourTimesThenHalfForTwo_AndKeepsAlpha(int scale, bool halves)
    {
        var workflow = ComfyWorkflowBuilder.BuildUpscale("x.png", "bilder/b", scale);

        Assert.Equal("ImageUpscaleWithModel", Node(workflow, "KN_Upscale")["class_type"]!.GetValue<string>());
        Assert.Equal(ImageEditRequest.UpscaleModel, Inputs(workflow, "KN_UpscaleModel")["model_name"]!.GetValue<string>());
        var joinFrom = Link(Inputs(workflow, "KN_JoinAlpha"), "image");
        if (halves)
        {
            Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_Half"), joinFrom);
            Assert.Equal(0.5, Inputs(workflow, "KN_Half")["scale_by"]!.GetValue<double>());
        }
        else
        {
            Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_Upscale"), joinFrom);
            Assert.DoesNotContain(workflow, n => n.Value!["_meta"]!["title"]!.GetValue<string>() == "KN_Half");
        }

        // Transparenz aus dem Original (LoadImage, Ausgang 1 = Maske) kommt wieder dazu.
        Assert.Equal(new JsonArray(ComfyWorkflowBuilder.NodeId(workflow, "KN_Source"), 1).ToJsonString(), Inputs(workflow, "KN_JoinAlpha")["alpha"]!.ToJsonString());
        AssertAllLinksExist(workflow);
        Assert.Throws<ArgumentOutOfRangeException>(() => ComfyWorkflowBuilder.BuildUpscale("x.png", "b", 3));
    }

    [Fact]
    public void Inpaint_WorksSmallThenPastesOnlyMaskedAreaIntoOriginalSize()
    {
        using var temp = new TempDirectory();
        var photo = temp.Combine("foto.jpg");
        File.WriteAllText(photo, "x");
        var edit = new ImageEditRequest(ImageEditOperation.Inpaint, photo, "blauer Himmel", temp.Combine("maske.png"), 4000, 3000);
        var (workWidth, workHeight) = edit.WorkSize;
        var request = new ImageRequest(edit.Prompt!, workWidth, workHeight, SourceImage: edit.SourceImage, Strength: 1.0);

        var workflow = ComfyWorkflowBuilder.BuildInpaint(request, ImageModelSet.Flux2Klein4B, "bilder/b", "foto.jpg", "maske.png", 4000, 3000);

        Assert.Equal(1536, Inputs(workflow, "KN_SourceScale")["width"]!.GetValue<int>());
        Assert.Equal(1152, Inputs(workflow, "KN_SourceScale")["height"]!.GetValue<int>());
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_Inpaint"), Link(Inputs(workflow, "KN_Denoise"), "latent_image"));
        Assert.Equal(4000, Inputs(workflow, "KN_ResultScale")["width"]!.GetValue<int>());
        Assert.Equal(3000, Inputs(workflow, "KN_ResultScale")["height"]!.GetValue<int>());
        var composite = Inputs(workflow, "KN_Composite");
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_Source"), Link(composite, "destination"));
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_ResultScale"), Link(composite, "source"));
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_SoftMaskOut"), Link(composite, "mask"));
        Assert.Equal(ComfyWorkflowBuilder.NodeId(workflow, "KN_Composite"), Link(Inputs(workflow, "KN_Save"), "images"));
        Assert.Equal(20, Inputs(workflow, "KN_GrowMask")["expand"]!.GetValue<int>());
        AssertAllLinksExist(workflow);
    }

    [Theory]
    [InlineData(4000, 3000, 1536, 1152)]
    [InlineData(1024, 1024, 1024, 1024)]
    [InlineData(300, 200, 768, 512)]
    [InlineData(1080, 1920, 864, 1536)]
    [InlineData(5000, 500, 1536, 512)]
    public void WorkSize_KeepsAspectRatioWithinLimits(int width, int height, int expectedWidth, int expectedHeight)
    {
        Assert.Equal((expectedWidth, expectedHeight), ImageEditRequest.FitSize(width, height));
    }

    [Fact]
    public void Request_AcceptsAnyPhotoSizeForInpaint()
    {
        using var temp = new TempDirectory();
        var source = temp.Combine("foto.jpg");
        var mask = temp.Combine("maske.png");
        File.WriteAllText(source, "x");
        File.WriteAllText(mask, "x");

        Assert.Null(new ImageEditRequest(ImageEditOperation.Inpaint, source, "Himmel", mask, 4032, 3024).Problem());
        Assert.Contains("zu klein", new ImageEditRequest(ImageEditOperation.Inpaint, source, "Himmel", mask, 40, 30).Problem(), StringComparison.Ordinal);
        Assert.Contains("Maske", new ImageEditRequest(ImageEditOperation.Inpaint, source, "Himmel", null, 800, 600).Problem(), StringComparison.Ordinal);
        Assert.Contains("Beschreib", new ImageEditRequest(ImageEditOperation.Inpaint, source, " ", mask, 800, 600).Problem(), StringComparison.Ordinal);
    }

    /// <summary>Echter Lauf über ComfyUI: Bild erzeugen, Hintergrund weg, 2×, Stelle ersetzen. Nur mit KINEXUS_VIDEO_TEST=1.</summary>
    [Fact]
    public void Build3D_PutsObjectOnWhiteWhenBackgroundRemovalIsThere()
    {
        var plain = ComfyWorkflowBuilder.Build3D("quelle.png", "3d/x", 42, removeBackground: false);
        Assert.Equal("hunyuan3d-dit-v2-mini.safetensors", plain[ComfyWorkflowBuilder.NodeId(plain, "KN_Checkpoint")]!["inputs"]!["ckpt_name"]!.GetValue<string>());
        Assert.Null(ComfyWorkflowBuilder.TryNodeId(plain, "KN_RemoveBackground"));

        var cutout = ComfyWorkflowBuilder.Build3D("quelle.png", "3d/x", 42, removeBackground: true);
        var encode = cutout[ComfyWorkflowBuilder.NodeId(cutout, "KN_VisionEncode")]!["inputs"]!["image"]!.AsArray();
        Assert.Equal(ComfyWorkflowBuilder.NodeId(cutout, "KN_OnWhite"), encode[0]!.GetValue<string>());
        Assert.Equal(0xFFFFFF, cutout[ComfyWorkflowBuilder.NodeId(cutout, "KN_White")]!["inputs"]!["color"]!.GetValue<int>());
        Assert.Equal(42L, cutout[ComfyWorkflowBuilder.NodeId(cutout, "KN_Denoise")]!["inputs"]!["seed"]!.GetValue<long>());
    }

    [Fact]
    public async Task RealRun_Creates3DModelFromImage()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KINEXUS_VIDEO_TEST") == "1", "Nur mit KINEXUS_VIDEO_TEST=1 (braucht die Grafikkarte).");
        var ct = TestContext.Current.CancellationToken;
        var paths = KiNexus.Core.Paths.AppPaths.Detect(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(KiNexus.Core.Paths.AppPaths.RootEnvironmentVariable));
        using var supervisor = new KiNexus.Core.Processes.ProcessSupervisor(Microsoft.Extensions.Logging.Abstractions.NullLogger<KiNexus.Core.Processes.ProcessSupervisor>.Instance);
        await using var backend = new ComfyVideoBackend(supervisor, Microsoft.Extensions.Logging.Abstractions.NullLogger<ComfyVideoBackend>.Instance,
            ComfyInstallation.For(Path.Combine(paths.Root, "engines")),
            new ComfyOptions(Path.Combine(paths.Root, "models", "video"), Path.Combine(paths.DataDirectory, "videos", "roh"),
                Path.Combine(paths.DataDirectory, "comfyui"), Path.Combine(paths.LogsDirectory, "image-3d-test.log"),
                ImageModelsDirectory: Path.Combine(paths.Root, "models", "image")));

        async Task<ImageDone> Run(IAsyncEnumerable<VideoProgress> job, string what)
        {
            var events = new List<VideoProgress>();
            await foreach (var e in job.WithCancellation(ct))
            {
                events.Add(e);
            }

            Assert.True(events[^1] is ImageDone, $"{what}: {events[^1]}");
            return (ImageDone)events[^1];
        }

        var photo = (await Run(backend.GenerateImageAsync(
            new ImageRequest("A red apple on a wooden table, studio photo, plain background.", 768, 768, Seed: 7), ImageModelSet.Known[0], ct), "Bild")).ImagePaths[0];
        var done = await Run(backend.GenerateImageEditAsync(new ImageEditRequest(ImageEditOperation.To3D, photo), null, ct), "3D");

        var model = done.ImagePaths[0];
        Assert.EndsWith(".glb", model, StringComparison.OrdinalIgnoreCase);
        var bytes = await File.ReadAllBytesAsync(model, ct);
        Assert.Equal("glTF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.True(bytes.Length > 50_000, $"GLB zu klein: {bytes.Length} Bytes");
        TestContext.Current.TestOutputHelper?.WriteLine($"3D: {bytes.Length / 1024} KB in {done.Seconds:0.0} s, {model}");

        // Mehrere Ansichten (Hunyuan3D-2mv): hier dreimal dasselbe Bild, prüft den Ablauf.
        var multi = await Run(backend.GenerateImageEditAsync(new ImageEditRequest(ImageEditOperation.To3D, photo) { Views3D = [photo, null, photo] }, null, ct), "3D mehrfach");
        var multiBytes = await File.ReadAllBytesAsync(multi.ImagePaths[0], ct);
        Assert.Equal("glTF", System.Text.Encoding.ASCII.GetString(multiBytes, 0, 4));
        TestContext.Current.TestOutputHelper?.WriteLine($"3D mehrfach: {multiBytes.Length / 1024} KB in {multi.Seconds:0.0} s");
    }

    [Fact]
    public void Build3D_UsesMultiViewModelWhenViewsAreThere()
    {
        var workflow = ComfyWorkflowBuilder.Build3D("vorne.png", "3d/x", 5, removeBackground: true, ["links.png", null, "rechts.png"]);
        var nodes = workflow.Select(n => n.Value!.AsObject()).ToList();

        Assert.Equal(ImageEditRequest.Model3DMulti, nodes.Single(n => n["class_type"]!.GetValue<string>() == "ImageOnlyCheckpointLoader")["inputs"]!["ckpt_name"]!.GetValue<string>());
        var conditioning = nodes.Single(n => n["class_type"]!.GetValue<string>() == "Hunyuan3Dv2ConditioningMultiView")["inputs"]!.AsObject();
        Assert.Equal(["front", "left", "right"], conditioning.Select(p => p.Key));
        Assert.Equal(3, nodes.Count(n => n["class_type"]!.GetValue<string>() == "CLIPVisionEncode"));
        Assert.Equal(3, nodes.Count(n => n["class_type"]!.GetValue<string>() == "RemoveBackground"));

        var single = ComfyWorkflowBuilder.Build3D("vorne.png", "3d/x", 5, removeBackground: false);
        Assert.Contains(single, n => n.Value!["class_type"]!.GetValue<string>() == "Hunyuan3Dv2Conditioning");
    }

    [Fact]
    public async Task RealRun_EditsAnImageAllThreeWays()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KINEXUS_VIDEO_TEST") == "1", "Nur mit KINEXUS_VIDEO_TEST=1 (braucht die Grafikkarte).");
        var ct = TestContext.Current.CancellationToken;
        var paths = KiNexus.Core.Paths.AppPaths.Detect(AppContext.BaseDirectory, Environment.GetEnvironmentVariable(KiNexus.Core.Paths.AppPaths.RootEnvironmentVariable));
        using var supervisor = new KiNexus.Core.Processes.ProcessSupervisor(Microsoft.Extensions.Logging.Abstractions.NullLogger<KiNexus.Core.Processes.ProcessSupervisor>.Instance);
        await using var backend = new ComfyVideoBackend(supervisor, Microsoft.Extensions.Logging.Abstractions.NullLogger<ComfyVideoBackend>.Instance,
            ComfyInstallation.For(Path.Combine(paths.Root, "engines")),
            new ComfyOptions(Path.Combine(paths.Root, "models", "video"), Path.Combine(paths.DataDirectory, "videos", "roh"),
                Path.Combine(paths.DataDirectory, "comfyui"), Path.Combine(paths.LogsDirectory, "image-edit-test.log"),
                ImageModelsDirectory: Path.Combine(paths.Root, "models", "image")));
        var models = ImageModelSet.Known[0];
        using var temp = new TempDirectory();
        var log = TestContext.Current.TestOutputHelper;

        async Task<string> Run(IAsyncEnumerable<VideoProgress> job, string what)
        {
            var events = new List<VideoProgress>();
            await foreach (var e in job.WithCancellation(ct))
            {
                events.Add(e);
            }

            Assert.True(events[^1] is ImageDone, $"{what}: {events[^1]}");
            var done = (ImageDone)events[^1];
            var (w, h, color) = PngInfo(done.ImagePaths[0]);
            log?.WriteLine($"{what}: {w}×{h}, Farbtyp {color}, {done.Seconds:0.0} s");
            return done.ImagePaths[0];
        }

        var photo = await Run(backend.GenerateImageAsync(
            new ImageRequest("A red apple on a wooden table in a garden, clear sky, photo.", 768, 512, Seed: 7), models, ct), "Erzeugt");
        var cutout = await Run(backend.GenerateImageEditAsync(new ImageEditRequest(ImageEditOperation.RemoveBackground, photo), null, ct), "Hintergrund");
        Assert.Equal(6, PngInfo(cutout).Color);

        var bigger = await Run(backend.GenerateImageEditAsync(new ImageEditRequest(ImageEditOperation.Upscale2x, cutout), null, ct), "2×");
        Assert.Equal((1536, 1024, 6), PngInfo(bigger));

        var mask = temp.Combine("maske.png");
        WriteMask(mask, 768, 512, 0, 0, 768, 160);
        var sky = await Run(backend.GenerateImageEditAsync(
            new ImageEditRequest(ImageEditOperation.Inpaint, photo, "a dramatic sunset sky with orange clouds", mask, 768, 512), models, ct), "Ersetzt");
        Assert.Equal(768, PngInfo(sky).Width);
        Assert.Equal(512, PngInfo(sky).Height);
    }

    /// <summary>Breite, Höhe und Farbtyp aus dem PNG-Kopf (6 = mit Transparenz).</summary>
    private static (int Width, int Height, int Color) PngInfo(string path)
    {
        var head = new byte[26];
        using (var file = File.OpenRead(path))
        {
            file.ReadExactly(head);
        }

        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(16)),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(20)), head[25]);
    }

    /// <summary>Schreibt eine schwarze Graustufen-PNG mit einem weissen Rechteck (die Maske).</summary>
    private static void WriteMask(string path, int width, int height, int x0, int y0, int x1, int y1)
    {
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++)
            {
                raw.WriteByte(x >= x0 && x < x1 && y >= y0 && y < y1 ? (byte)255 : (byte)0);
            }
        }

        var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(zlib);
        }

        using var png = File.Create(path);
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);

        static void Chunk(Stream stream, string type, byte[] data)
        {
            var length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            stream.Write(length);
            var typed = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            stream.Write(typed);
            var crc = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typed));
            stream.Write(crc);
        }

        static uint Crc32(byte[] bytes)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in bytes)
            {
                crc ^= b;
                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }

            return ~crc;
        }
    }

    [Fact]
    public void Tool_FindsLastImageOfTheWholeChat_NotVideoFramesOrAudio()
    {
        using var temp = new TempDirectory();
        string Make(string name)
        {
            var path = temp.Combine(name);
            File.WriteAllText(path, "x");
            return path;
        }

        var generated = Make("bild-vom-tool-bild.png");
        var video = Make("clip.mp4");
        var thumbnail = Make("clip.png");
        var lastFrame = Make("clip.last.png");
        var audio = Make("lied.mp3");
        var invocation = new ToolInvocation(1, new KiProfile(), "grösser", [])
        {
            ChatMedia = [generated, video, thumbnail, lastFrame, audio],
        };

        Assert.Equal(generated, ImageEditTool.LastChatImage(invocation));
        Assert.Null(ImageEditTool.LastChatImage(invocation with { ChatMedia = [video, thumbnail, audio] }));
        Assert.True(AttachmentStore.IsVideo(video));
    }
}
