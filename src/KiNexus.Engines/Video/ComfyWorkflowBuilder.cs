using System.Text.Json.Nodes;
using KiNexus.Core.Video;

namespace KiNexus.Engines.Video;

/// <summary>
/// Füllt die Workflow-Vorlage für ComfyUI aus (Prompt, Grösse, Seed, Modelldateien …).
/// Die Knoten findet er über ihren Titel (KN_…), nicht über die Nummer. So überlebt die Vorlage kleine Änderungen.
/// </summary>
public static class ComfyWorkflowBuilder
{
    public const string TextToVideoTemplate = "ltx23-text-zu-video.json";

    /// <param name="filenamePrefix">Name der Videodatei ohne Endung. ComfyUI hängt "_00001_.mp4" an.</param>
    /// <param name="startImageName">Bild zu Video: Dateiname des Startbilds im Eingabe-Ordner von ComfyUI.</param>
    public static JsonObject Build(VideoRequest request, VideoModelSet models, string filenamePrefix, string? startImageName = null)
    {
        if (request.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(request));
        }

        var workflow = LoadTemplate(TextToVideoTemplate);
        Inputs(workflow, "KN_Model")["unet_name"] = models.Model;
        var textEncoder = Inputs(workflow, "KN_TextEncoder");
        textEncoder["clip_name1"] = models.TextEncoder;
        textEncoder["clip_name2"] = models.TextProjection;
        Inputs(workflow, "KN_VideoVae")["vae_name"] = models.VideoVae;
        Inputs(workflow, "KN_AudioVae")["ckpt_name"] = models.AudioVae;
        Inputs(workflow, "KN_Prompt")["text"] = request.Prompt.Trim();
        Inputs(workflow, "KN_Conditioning")["frame_rate"] = request.FrameRate;
        var videoLatent = Inputs(workflow, "KN_VideoLatent");
        videoLatent["width"] = request.Width;
        videoLatent["height"] = request.Height;
        videoLatent["length"] = request.Frames;
        var audioLatent = Inputs(workflow, "KN_AudioLatent");
        audioLatent["frames_number"] = request.Frames;
        audioLatent["frame_rate"] = request.FrameRate;
        Inputs(workflow, "KN_Seed")["noise_seed"] = request.Seed;
        SetSchedule(workflow, models);
        Inputs(workflow, "KN_Guider")["cfg"] = models.Guidance;
        Inputs(workflow, "KN_CreateVideo")["fps"] = request.FrameRate;
        Inputs(workflow, "KN_Save")["filename_prefix"] = filenamePrefix;

        // Vorschaubild für die Galerie: ein Bild aus der Mitte des Videos.
        Inputs(workflow, "KN_Thumbnail")["batch_index"] = request.Frames / 2;
        Inputs(workflow, "KN_SaveThumbnail")["filename_prefix"] = filenamePrefix + "_vorschau";
        if (request.SaveLastFrame)
        {
            // Szenen: das letzte Bild als PNG. Es ist das Startbild der nächsten Szene.
            var frames = Inputs(workflow, "KN_Thumbnail")["image"]!.DeepClone();
            AddNode(workflow, "36", "ImageFromBatch", "KN_LastFrame", new JsonObject { ["image"] = frames, ["batch_index"] = request.Frames - 1, ["length"] = 1 });
            AddNode(workflow, "37", "SaveImage", "KN_SaveLastFrame", new JsonObject
            {
                ["images"] = new JsonArray("36", 0),
                ["filename_prefix"] = filenamePrefix + "_ende",
            });
        }

        SetNegativePrompt(workflow, string.IsNullOrWhiteSpace(request.NegativePrompt) ? models.DefaultNegativePrompt : request.NegativePrompt, models.Guidance);
        if (!request.WithAudio)
        {
            RemoveAudio(workflow);
        }

        if (request.StartImagePath is not null)
        {
            AddStartImage(workflow, request, startImageName ?? throw new ArgumentException("Für Bild zu Video fehlt der Name des Startbilds.", nameof(startImageName)));
        }

        return workflow;
    }

    /// <summary>
    /// Bild-Auftrag (Bauplan Bild, B1): eine Vorlage pro Modell-Art. Alle Bilder entstehen in einem Durchgang (batch_size),
    /// so lädt das Modell nur einmal. Gleicher Seed, gleicher Prompt und gleiche Anzahl ergeben dieselben Bilder.
    /// </summary>
    /// <param name="filenamePrefix">Name der Bilddateien ohne Endung, z.B. "bilder/2026-11-03_101500_seed42".</param>
    /// <param name="referenceNames">Referenzbilder: Dateinamen im Eingabe-Ordner von ComfyUI, in derselben Reihenfolge wie im Auftrag.</param>
    /// <param name="sourceName">Bild zu Bild: Dateiname der Vorlage im Eingabe-Ordner von ComfyUI. Null = ohne Vorlage.</param>
    public static JsonObject BuildImage(ImageRequest request, ImageModelSet models, string filenamePrefix, IReadOnlyList<string>? referenceNames = null,
        string? sourceName = null)
    {
        if (request.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(request));
        }

        var workflow = LoadTemplate(TemplateFor(models.Family));
        Inputs(workflow, "KN_Model")["unet_name"] = models.Model;
        Inputs(workflow, "KN_TextEncoder")["clip_name"] = models.TextEncoder;
        Inputs(workflow, "KN_Vae")["vae_name"] = models.Vae;
        Inputs(workflow, "KN_Prompt")["text"] = request.Prompt.Trim();
        var latent = Inputs(workflow, "KN_Latent");
        latent["width"] = request.Width;
        latent["height"] = request.Height;
        latent["batch_size"] = request.Count;
        Inputs(workflow, "KN_Save")["filename_prefix"] = filenamePrefix;
        switch (models.Family)
        {
            case ImageModelFamily.Flux2Klein:
                var sigmas = Inputs(workflow, "KN_Sigmas");
                sigmas["steps"] = models.Steps;
                sigmas["width"] = request.Width;
                sigmas["height"] = request.Height;
                Inputs(workflow, "KN_Seed")["noise_seed"] = request.Seed;
                Inputs(workflow, "KN_Guider")["cfg"] = models.Guidance;
                AddReferences(workflow, referenceNames ?? []);
                if (sourceName is not null)
                {
                    // Nur die letzten Rausch-Stufen rechnen: Stärke 0.8 = die letzten 80 %.
                    AddNode(workflow, "60", "SplitSigmasDenoise", "KN_Strength", new JsonObject
                    {
                        ["sigmas"] = new JsonArray(NodeId(workflow, "KN_Sigmas"), 0),
                        ["denoise"] = request.Strength,
                    });
                    Inputs(workflow, "KN_Denoise")["sigmas"] = new JsonArray("60", 1);
                }

                break;
            case ImageModelFamily.ZImageTurbo when referenceNames is { Count: > 0 }:
                throw new ArgumentException($"{models.Name} kann keine Referenzbilder nutzen.", nameof(referenceNames));
            case ImageModelFamily.ZImageTurbo:
                var denoise = Inputs(workflow, "KN_Denoise");
                denoise["seed"] = request.Seed;
                denoise["steps"] = models.Steps;
                denoise["cfg"] = models.Guidance;
                if (sourceName is not null)
                {
                    denoise["denoise"] = request.Strength;
                }

                break;
        }

        if (sourceName is not null)
        {
            AddSource(workflow, request, sourceName);
        }

        return workflow;
    }

    public static JsonObject BuildBackgroundRemoval(string sourceName, string filenamePrefix)
    {
        var workflow = LoadTemplate("bild-hintergrund-entfernen.json");
        Inputs(workflow, "KN_Source")["image"] = sourceName;
        Inputs(workflow, "KN_Save")["filename_prefix"] = filenamePrefix;
        return workflow;
    }

    /// <summary>
    /// 3D aus Bild (Hunyuan3D-2mini, in ComfyUI eingebaut): Bild → Form als Voxel → Netz → GLB.
    /// Mit removeBackground wird das Objekt zuerst freigestellt und auf Weiss gesetzt (BiRefNet), das gibt sauberere Formen.
    /// </summary>
    /// <param name="views">Mehr Ansichten für Hunyuan3D-2mv: links, hinten, rechts (Dateinamen in ComfyUI/input, je null = fehlt).
    /// Ist mindestens eine da, rechnet das Mehrfach-Modell <see cref="ImageEditRequest.Model3DMulti"/>; das Ausgangsbild ist dann „vorne“.</param>
    public static JsonObject Build3D(string sourceName, string filenamePrefix, long seed, bool removeBackground, IReadOnlyList<string?>? views = null)
    {
        var workflow = LoadTemplate("bild-zu-3d.json");
        Inputs(workflow, "KN_Source")["image"] = sourceName;
        Inputs(workflow, "KN_Denoise")["seed"] = seed;
        Inputs(workflow, "KN_Save")["filename_prefix"] = filenamePrefix;

        // Freistellen und auf Weiss setzen (gibt sauberere Formen). Liefert den Ausgang mit dem fertigen Bild.
        JsonArray Prepared(JsonArray image, int baseId)
        {
            if (!removeBackground)
            {
                return image;
            }

            string Id(int offset) => (baseId + offset).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var suffix = baseId == 20 ? "" : $"_{baseId}"; // vorne behält die alten Namen
            AddNode(workflow, Id(0), "LoadBackgroundRemovalModel", $"KN_BackgroundModel{suffix}", new JsonObject { ["bg_removal_name"] = ImageEditRequest.BackgroundRemovalModel });
            AddNode(workflow, Id(1), "RemoveBackground", $"KN_RemoveBackground{suffix}", new JsonObject { ["bg_removal_model"] = new JsonArray(Id(0), 0), ["image"] = image.DeepClone() });
            AddNode(workflow, Id(2), "GetImageSize", $"KN_Size{suffix}", new JsonObject { ["image"] = image.DeepClone() });
            AddNode(workflow, Id(3), "EmptyImage", $"KN_White{suffix}", new JsonObject
            {
                ["width"] = new JsonArray(Id(2), 0), ["height"] = new JsonArray(Id(2), 1), ["batch_size"] = 1, ["color"] = 0xFFFFFF,
            });
            AddNode(workflow, Id(4), "ImageCompositeMasked", $"KN_OnWhite{suffix}", new JsonObject
            {
                ["destination"] = new JsonArray(Id(3), 0), ["source"] = image.DeepClone(), ["x"] = 0, ["y"] = 0, ["resize_source"] = false, ["mask"] = new JsonArray(Id(1), 0),
            });
            return new JsonArray(Id(4), 0);
        }

        Inputs(workflow, "KN_VisionEncode")["image"] = Prepared(new JsonArray(NodeId(workflow, "KN_Source"), 0), 20);
        if (views is null || views.All(v => v is null))
        {
            return workflow;
        }

        // Mehrfach-Ansicht: gleicher Ablauf, anderes Modell, Conditioning aus bis zu vier Ansichten.
        Inputs(workflow, "KN_Checkpoint")["ckpt_name"] = ImageEditRequest.Model3DMulti;
        var conditioning = workflow[NodeId(workflow, "KN_Conditioning")]!.AsObject();
        conditioning["class_type"] = "Hunyuan3Dv2ConditioningMultiView";
        conditioning["inputs"] = new JsonObject { ["front"] = new JsonArray(NodeId(workflow, "KN_VisionEncode"), 0) };
        string[] slots = ["left", "back", "right"];
        for (var i = 0; i < Math.Min(3, views.Count); i++)
        {
            if (views[i] is not { } view)
            {
                continue;
            }

            var load = (40 + (i * 20)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var encode = (41 + (i * 20)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            AddNode(workflow, load, "LoadImage", $"KN_View_{slots[i]}", new JsonObject { ["image"] = view });
            var image = Prepared(new JsonArray(load, 0), 45 + (i * 20));
            AddNode(workflow, encode, "CLIPVisionEncode", $"KN_VisionEncode_{slots[i]}", new JsonObject
            {
                ["clip_vision"] = new JsonArray(NodeId(workflow, "KN_Checkpoint"), 1), ["image"] = image, ["crop"] = "none",
            });
            conditioning["inputs"]!.AsObject()[slots[i]] = new JsonArray(encode, 0);
        }

        return workflow;
    }

    public static JsonObject BuildUpscale(string sourceName, string filenamePrefix, int scale)
    {
        if (scale is not (2 or 4))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Es gehen nur 2× oder 4×.");
        }

        // Real-ESRGAN rechnet immer 4×. Für 2× wird das Ergebnis danach halbiert (schärfer als direkt 2×).
        var workflow = LoadTemplate("bild-hochskalieren.json");
        Inputs(workflow, "KN_Source")["image"] = sourceName;
        Inputs(workflow, "KN_Save")["filename_prefix"] = filenamePrefix;
        if (scale == 2)
        {
            AddNode(workflow, "10", "ImageScaleBy", "KN_Half", new JsonObject
            {
                ["image"] = new JsonArray(NodeId(workflow, "KN_Upscale"), 0),
                ["upscale_method"] = "lanczos",
                ["scale_by"] = 0.5,
            });
            Inputs(workflow, "KN_JoinAlpha")["image"] = new JsonArray("10", 0);
        }

        return workflow;
    }

    /// <summary>
    /// Stellen ersetzen (N3): Das Modell rechnet in einer passenden Grösse (<paramref name="request"/>), nur unter der Maske neu.
    /// Danach wird das Ergebnis auf die Originalgrösse gebracht und nur unter der (etwas grösseren, weichen) Maske ins Original gesetzt.
    /// So bleibt der Rest des Bildes Pixel für Pixel gleich, auch bei grossen Fotos.
    /// </summary>
    public static JsonObject BuildInpaint(ImageRequest request, ImageModelSet models, string filenamePrefix, string sourceName, string maskName,
        int originalWidth, int originalHeight)
    {
        if (request.SourceImage is null)
        {
            throw new ArgumentException("Für Inpainting fehlt das Ausgangsbild.", nameof(request));
        }

        var workflow = BuildImage(request, models, filenamePrefix, sourceName: sourceName);
        AddInpaintMask(workflow, request, maskName);
        AddNode(workflow, "70", "ImageScale", "KN_ResultScale", new JsonObject
        {
            ["image"] = new JsonArray(NodeId(workflow, "KN_DecodeImage"), 0),
            ["upscale_method"] = "lanczos",
            ["width"] = originalWidth,
            ["height"] = originalHeight,
            ["crop"] = "disabled",
        });
        AddNode(workflow, "71", "ImageToMask", "KN_FullMask", new JsonObject { ["image"] = new JsonArray("65", 0), ["channel"] = "red" });
        AddNode(workflow, "72", "GrowMask", "KN_GrowMask", new JsonObject
        {
            ["mask"] = new JsonArray("71", 0),
            ["expand"] = Math.Max(4, Math.Max(originalWidth, originalHeight) / 200),
            ["tapered_corners"] = true,
        });
        AddNode(workflow, "73", "MaskToImage", "KN_MaskAsImage", new JsonObject { ["mask"] = new JsonArray("72", 0) });
        // Weicher Rand: Maske stark verkleinern und wieder vergrössern (ImageBlur ist nicht in jeder ComfyUI-Installation geladen).
        AddNode(workflow, "74", "ImageScale", "KN_SoftMask", new JsonObject
        {
            ["image"] = new JsonArray("73", 0),
            ["upscale_method"] = "area",
            ["width"] = Math.Max(8, originalWidth / 12),
            ["height"] = Math.Max(8, originalHeight / 12),
            ["crop"] = "disabled",
        });
        AddNode(workflow, "77", "ImageScale", "KN_SoftMaskBack", new JsonObject
        {
            ["image"] = new JsonArray("74", 0),
            ["upscale_method"] = "bilinear",
            ["width"] = originalWidth,
            ["height"] = originalHeight,
            ["crop"] = "disabled",
        });
        AddNode(workflow, "75", "ImageToMask", "KN_SoftMaskOut", new JsonObject { ["image"] = new JsonArray("77", 0), ["channel"] = "red" });
        AddNode(workflow, "76", "ImageCompositeMasked", "KN_Composite", new JsonObject
        {
            ["destination"] = new JsonArray(NodeId(workflow, "KN_Source"), 0),
            ["source"] = new JsonArray("70", 0),
            ["x"] = 0,
            ["y"] = 0,
            ["resize_source"] = false,
            ["mask"] = new JsonArray("75", 0),
        });
        Inputs(workflow, "KN_Save")["images"] = new JsonArray("76", 0);
        return workflow;
    }

    private static void AddInpaintMask(JsonObject workflow, ImageRequest request, string maskName)
    {
        AddNode(workflow, "65", "LoadImage", "KN_MaskImage", new JsonObject { ["image"] = maskName });
        AddNode(workflow, "66", "ImageScale", "KN_MaskScale", new JsonObject
        {
            ["image"] = new JsonArray("65", 0),
            ["upscale_method"] = "nearest-exact",
            ["width"] = request.Width,
            ["height"] = request.Height,
            ["crop"] = "center",
        });
        AddNode(workflow, "67", "ImageToMask", "KN_Mask", new JsonObject
        {
            ["image"] = new JsonArray("66", 0),
            ["channel"] = "red",
        });
        AddNode(workflow, "68", "SetLatentNoiseMask", "KN_Inpaint", new JsonObject
        {
            ["samples"] = new JsonArray(NodeId(workflow, "KN_SourceLatent"), 0),
            ["mask"] = new JsonArray("67", 0),
        });
        Inputs(workflow, "KN_Denoise")["latent_image"] = new JsonArray("68", 0);
    }

    /// <summary>
    /// Bild zu Bild: Vorlage laden, auf das Format zuschneiden (Mitte), mit der VAE ins Latent rechnen und für jedes Bild
    /// wiederholen. Dieses Latent ersetzt das leere. Das Rauschen kommt beim Entrauschen dazu, darum werden die Bilder verschieden.
    /// </summary>
    private static void AddSource(JsonObject workflow, ImageRequest request, string sourceName)
    {
        AddNode(workflow, "61", "LoadImage", "KN_Source", new JsonObject { ["image"] = sourceName });
        AddNode(workflow, "62", "ImageScale", "KN_SourceScale", new JsonObject
        {
            ["image"] = new JsonArray("61", 0),
            ["upscale_method"] = "lanczos",
            ["width"] = request.Width,
            ["height"] = request.Height,
            ["crop"] = "center",
        });
        AddNode(workflow, "63", "VAEEncode", "KN_SourceEncode", new JsonObject
        {
            ["pixels"] = new JsonArray("62", 0),
            ["vae"] = new JsonArray(NodeId(workflow, "KN_Vae"), 0),
        });
        AddNode(workflow, "64", "RepeatLatentBatch", "KN_SourceLatent", new JsonObject
        {
            ["samples"] = new JsonArray("63", 0),
            ["amount"] = request.Count,
        });
        Inputs(workflow, "KN_Denoise")["latent_image"] = new JsonArray("64", 0);
    }

    /// <summary>
    /// FLUX.2 klein: Jedes Referenzbild wird auf höchstens 1024 Pixel (lange Seite) verkleinert, mit der VAE ins Latent
    /// gerechnet und per ReferenceLatent an den Prompt gehängt. Mehrere hängen hintereinander (in B0 geprüft).
    /// ImageScaleToMaxDimension statt ImageScaleToTotalPixels: Dieser braucht das Paket kornia, das nicht installiert ist.
    /// </summary>
    private static void AddReferences(JsonObject workflow, IReadOnlyList<string> referenceNames)
    {
        var vae = NodeId(workflow, "KN_Vae");
        var positive = new JsonArray(NodeId(workflow, "KN_Prompt"), 0);
        for (var i = 0; i < referenceNames.Count; i++)
        {
            var id = 40 + 4 * i;
            var number = i + 1;
            AddNode(workflow, Id(id), "LoadImage", $"KN_Reference{number}", new JsonObject { ["image"] = referenceNames[i] });
            AddNode(workflow, Id(id + 1), "ImageScaleToMaxDimension", $"KN_ReferenceScale{number}", new JsonObject
            {
                ["image"] = new JsonArray(Id(id), 0),
                ["upscale_method"] = "lanczos",
                ["largest_size"] = 1024,
            });
            AddNode(workflow, Id(id + 2), "VAEEncode", $"KN_ReferenceEncode{number}", new JsonObject
            {
                ["pixels"] = new JsonArray(Id(id + 1), 0),
                ["vae"] = new JsonArray(vae, 0),
            });
            AddNode(workflow, Id(id + 3), "ReferenceLatent", $"KN_ReferenceLatent{number}", new JsonObject
            {
                ["conditioning"] = positive,
                ["latent"] = new JsonArray(Id(id + 2), 0),
            });
            positive = new JsonArray(Id(id + 3), 0);
        }

        if (referenceNames.Count > 0)
        {
            Inputs(workflow, "KN_Guider")["positive"] = positive;
        }

        static string Id(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string TemplateFor(ImageModelFamily family) => family switch
    {
        ImageModelFamily.Flux2Klein => "flux2-klein-bild.json",
        ImageModelFamily.ZImageTurbo => "z-image-bild.json",
        _ => throw new ArgumentOutOfRangeException(nameof(family), family, "Unbekannte Art von Bildmodell."),
    };

    /// <summary>
    /// Bild zu Video: Startbild laden, auf die Grösse des Videos zuschneiden (Mitte), leicht komprimieren wie bei Lightricks
    /// (sonst bleibt das Bild oft stehen) und als erstes Bild ins Latent setzen. Das Modell rechnet von dort weiter.
    /// </summary>
    private static void AddStartImage(JsonObject workflow, VideoRequest request, string imageName)
    {
        var vae = NodeId(workflow, "KN_VideoVae");
        var videoLatent = NodeId(workflow, "KN_VideoLatent");
        AddNode(workflow, "30", "LoadImage", "KN_StartImage", new JsonObject { ["image"] = imageName });
        AddNode(workflow, "31", "ImageScale", "KN_StartScale", new JsonObject
        {
            ["image"] = new JsonArray("30", 0),
            ["upscale_method"] = "lanczos",
            ["width"] = request.Width,
            ["height"] = request.Height,
            ["crop"] = "center",
        });
        AddNode(workflow, "32", "LTXVPreprocess", "KN_StartPreprocess", new JsonObject { ["image"] = new JsonArray("31", 0), ["img_compression"] = 35 });
        AddNode(workflow, "33", "LTXVImgToVideoInplace", "KN_ImageToVideo", new JsonObject
        {
            ["vae"] = new JsonArray(vae, 0),
            ["image"] = new JsonArray("32", 0),
            ["latent"] = new JsonArray(videoLatent, 0),
            ["strength"] = 1.0,
            ["bypass"] = false,
        });
        Inputs(workflow, "KN_ConcatAV")["video_latent"] = new JsonArray("33", 0);
    }

    private static void AddNode(JsonObject workflow, string id, string classType, string title, JsonObject inputs)
    {
        if (workflow.ContainsKey(id))
        {
            throw new InvalidOperationException($"Die Vorlage hat schon einen Knoten {id}.");
        }

        workflow[id] = new JsonObject { ["class_type"] = classType, ["_meta"] = new JsonObject { ["title"] = title }, ["inputs"] = inputs };
    }

    /// <summary>Knoten-Nummer → Titel, z.B. "15" → "KN_Denoise". Damit übersetzt das Backend die Meldungen von ComfyUI.</summary>
    public static IReadOnlyDictionary<string, string> Titles(JsonObject workflow) =>
        workflow.Where(node => Title(node.Value) is not null).ToDictionary(node => node.Key, node => Title(node.Value)!);

    /// <summary>Die Nummer des Knotens mit diesem Titel.</summary>
    /// <summary>Wie <see cref="NodeId"/>, aber null, wenn es den Knoten nicht gibt.</summary>
    public static string? TryNodeId(JsonObject workflow, string title) =>
        workflow.FirstOrDefault(node => Title(node.Value) == title).Key;

    public static string NodeId(JsonObject workflow, string title) =>
        workflow.FirstOrDefault(node => Title(node.Value) == title).Key
        ?? throw new InvalidOperationException($"Die Vorlage hat keinen Knoten {title}.");

    public const string MusicTemplate = "ace-step15-musik.json";

    /// <summary>Musik mit ACE-Step 1.5 (Vorlage wie „Text to Audio (ACE-Step 1.5)“ aus ComfyUI, mit dem 1.7B-Planer).</summary>
    public static JsonObject BuildMusic(MusicRequest request, MusicModelSet models, string filenamePrefix)
    {
        if (request.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(request));
        }

        var workflow = LoadTemplate(MusicTemplate);
        Inputs(workflow, "KN_Model")["unet_name"] = models.Model;
        var encoder = Inputs(workflow, "KN_TextEncoder");
        encoder["clip_name1"] = models.TextEncoder;
        encoder["clip_name2"] = models.PlannerModel;
        Inputs(workflow, "KN_Vae")["vae_name"] = models.Vae;
        var prompt = Inputs(workflow, "KN_Prompt");
        prompt["tags"] = request.Tags.Trim();
        prompt["lyrics"] = request.EffectiveLyrics;
        prompt["seed"] = request.Seed;
        prompt["bpm"] = request.Bpm;
        prompt["duration"] = request.Seconds;
        prompt["timesignature"] = request.TimeSignature;
        prompt["language"] = request.Language;
        prompt["keyscale"] = request.KeyScale;
        Inputs(workflow, "KN_Latent")["seconds"] = request.Seconds;
        Inputs(workflow, "KN_Shift")["shift"] = models.Shift;
        if (models.Lora is { } lora)
        {
            // LoRA zwischen Modell und Verschiebung: Modell → LoRA → AuraFlow-Shift → Sampler.
            AddNode(workflow, "20", "LoraLoaderModelOnly", "KN_Lora", new JsonObject
            {
                ["model"] = new JsonArray(NodeId(workflow, "KN_Model"), 0),
                ["lora_name"] = lora,
                ["strength_model"] = models.LoraStrength,
            });
            Inputs(workflow, "KN_Shift")["model"] = new JsonArray("20", 0);
        }

        var denoise = Inputs(workflow, "KN_Denoise");
        denoise["seed"] = request.Seed;
        denoise["steps"] = models.Steps;
        Inputs(workflow, "KN_Save")["filename_prefix"] = filenamePrefix;
        return workflow;
    }

    internal static JsonObject LoadTemplate(string name)
    {
        using var stream = typeof(ComfyWorkflowBuilder).Assembly.GetManifestResourceStream("KiNexus.Video." + name)
            ?? throw new InvalidOperationException($"Workflow-Vorlage {name} fehlt in der DLL.");
        return JsonNode.Parse(stream)?.AsObject() ?? throw new InvalidOperationException($"Workflow-Vorlage {name} ist leer.");
    }

    /// <summary>
    /// distilled: feste Rausch-Stufen (ManualSigmas). dev: ComfyUI rechnet die Stufen selbst (LTXVScheduler,
    /// Werte wie im Workflow von Unsloth), passend zur Grösse des Latents.
    /// </summary>
    private static void SetSchedule(JsonObject workflow, VideoModelSet models)
    {
        if (models.Sigmas is { } sigmas)
        {
            Inputs(workflow, "KN_Sigmas")["sigmas"] = sigmas;
            return;
        }

        workflow[NodeId(workflow, "KN_Sigmas")] = new JsonObject
        {
            ["class_type"] = "LTXVScheduler",
            ["_meta"] = new JsonObject { ["title"] = "KN_Sigmas" },
            ["inputs"] = new JsonObject
            {
                ["steps"] = models.SchedulerSteps,
                ["max_shift"] = 2.05,
                ["base_shift"] = 0.95,
                ["stretch"] = true,
                ["terminal"] = 0.1,
                ["latent"] = new JsonArray(NodeId(workflow, "KN_ConcatAV"), 0),
            },
        };
    }

    /// <summary>
    /// Mit CFG 1 rechnet das Modell ohne Negativ-Prompt. Statt ihn mit Gemma zu lesen (ca. 4 s), gibt es dann
    /// "keine Bedingung" (ConditioningZeroOut). Nur mit CFG über 1 und Text wird er wirklich gelesen.
    /// </summary>
    private static void SetNegativePrompt(JsonObject workflow, string? negativePrompt, double guidance)
    {
        if (guidance > 1 && !string.IsNullOrWhiteSpace(negativePrompt))
        {
            Inputs(workflow, "KN_NegativePrompt")["text"] = negativePrompt.Trim();
            return;
        }

        var id = NodeId(workflow, "KN_NegativePrompt");
        workflow[id] = new JsonObject
        {
            ["class_type"] = "ConditioningZeroOut",
            ["_meta"] = new JsonObject { ["title"] = "KN_NegativePrompt" },
            ["inputs"] = new JsonObject { ["conditioning"] = new JsonArray(NodeId(workflow, "KN_Prompt"), 0) },
        };
    }

    /// <summary>Ohne Ton: Die Tonspur wird nicht dekodiert und nicht ins Video gepackt (das Modell rechnet sie trotzdem mit).</summary>
    private static void RemoveAudio(JsonObject workflow)
    {
        workflow.Remove(NodeId(workflow, "KN_DecodeAudio"));
        Inputs(workflow, "KN_CreateVideo").Remove("audio");
    }

    private static JsonObject Inputs(JsonObject workflow, string title) =>
        workflow[NodeId(workflow, title)]!["inputs"]!.AsObject();

    private static string? Title(JsonNode? node) => node?["_meta"]?["title"]?.GetValue<string>();
}
