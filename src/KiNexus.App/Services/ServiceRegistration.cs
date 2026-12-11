using System.IO;
using System.Net.Http;
using KiNexus.App.ViewModels;
using KiNexus.App.Views;
using KiNexus.Core.Hardware;
using KiNexus.Core.Chats;
using KiNexus.Core.Inference;
using KiNexus.Core.IO;
using KiNexus.Core.Kis;
using KiNexus.Core.Knowledge;
using KiNexus.Core.Models;
using KiNexus.Core.Paths;
using KiNexus.Core.Processes;
using KiNexus.Core.Protocols;
using KiNexus.Core.Resources;
using KiNexus.Core.Settings;
using KiNexus.Core.Tools;
using KiNexus.Core.Video;
using KiNexus.Engines;
using KiNexus.Engines.HuggingFace;
using KiNexus.Engines.Knowledge;
using KiNexus.Engines.LlamaCpp;
using KiNexus.Engines.Ollama;
using KiNexus.Engines.OpenWebUi;
using KiNexus.Engines.Tools;
using KiNexus.Engines.Training;
using KiNexus.Engines.Video;
using KiNexus.Engines.Voice;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace KiNexus.App.Services;

/// <summary>
/// Meldet alle Dienste, ViewModels und Fenster an (Dependency Injection).
/// So muss keine Klasse ihre Abhängigkeiten selbst erstellen.
/// </summary>
/// <remarks>
/// Dienste, die Pfade oder Ports aus den Einstellungen brauchen, werden erst beim ersten Gebrauch erstellt.
/// Dann sind die Einstellungen schon geladen. Änderungen an Pfaden und Ports wirken darum erst nach einem Neustart.
/// </remarks>
public static class ServiceRegistration
{
    public static ServiceProvider Build(AppPaths paths)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder => builder.ClearProviders().AddSerilog(dispose: false));
        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<ISettingsService>(provider =>
            new SettingsService(paths.SettingsFile, provider.GetRequiredService<ILogger<SettingsService>>()));
        services.AddSingleton<ThemeService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IShellService, ShellService>();

        AddEngines(services, paths);
        AddChats(services, paths);
        foreach (var module in Modules.AppModules.Loaded)
        {
            module.ConfigureServices(services, paths);
        }

        services.AddSingleton<CreateHubViewModel>();
        services.AddSingleton<KiEditorServices>();
        services.AddSingleton<TuningViewModel>();
        services.AddSingleton<SystemPromptViewModel>();
        services.AddSingleton<TrainingViewModel>();
        services.AddSingleton(provider => new KiNexus.Core.Training.CustomTrainingModels(Path.Combine(paths.DataDirectory, "training", "eigene-modelle.json"),
            provider.GetRequiredService<ILogger<KiNexus.Core.Training.CustomTrainingModels>>()));
        services.AddSingleton<VideoViewModel>();
        services.AddSingleton<VoicesViewModel>();
        services.AddSingleton(_ => new MusicLibrary(Path.Combine(paths.DataDirectory, "musik")));
        services.AddSingleton<MusicViewModel>();
        services.AddSingleton<ProtocolViewModel>();
        services.AddSingleton<MixerViewModel>();
        services.AddSingleton<ArenaViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<SettingsWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static void AddEngines(ServiceCollection services, AppPaths paths)
    {
        services.AddSingleton<IKiRegistry>(provider => new KiRegistry(paths.KisDirectory, provider.GetRequiredService<ILogger<KiRegistry>>()));
        services.AddSingleton(provider => new ModelLibrary(
            paths.Resolve(Settings(provider).Paths.Models), provider.GetRequiredService<ILogger<ModelLibrary>>()));
        services.AddSingleton<IHardwareDetector, HardwareDetector>();
        services.AddSingleton<IResourceMonitor>(provider => new ResourceMonitor(
            provider.GetRequiredService<ILogger<ResourceMonitor>>(), provider.GetRequiredService<IHardwareDetector>()));
        services.AddSingleton<ProcessSupervisor>();

        services.AddSingleton(_ => new OllamaModelStore(OllamaModelStore.DefaultDirectory()));
        services.AddSingleton<OllamaImporter>();
        services.AddSingleton<ModelFactsProvider>();

        // Aus Ollamas Ordnern wird nie verschoben (Bauplan: Ollama-Dateien nie verändern).
        services.AddSingleton(provider => new ModelImporter(
            provider.GetRequiredService<ModelLibrary>(),
            [provider.GetRequiredService<OllamaModelStore>().ModelsDirectory,
             Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama")],
            provider.GetRequiredService<ILogger<ModelImporter>>()));

        // Hugging Face: Token verschlüsselt (DPAPI) in data/hf-token.bin.
        services.AddSingleton(_ => new SecretStore(Path.Combine(paths.DataDirectory, "hf-token.bin")));
        services.AddSingleton(provider =>
        {
            var tokens = provider.GetRequiredService<SecretStore>();
            return new HuggingFaceClient(tokens.Load);
        });
        // K3: safetensors in GGUF umwandeln (Python-Umgebung vom Training, llama-quantize aus engines/llama.cpp).
        services.AddSingleton<IModelConverter>(provider =>
        {
            var engines = paths.Resolve(Settings(provider).Paths.Engines);
            var training = KiNexus.Engines.Training.TrainingInstallation.For(paths, engines);
            return new GgufConverter(provider.GetRequiredService<ProcessSupervisor>(), training.PythonExe, training.ConvertScriptsDir,
                Path.Combine(engines, "llama.cpp", "llama-quantize.exe"), Path.Combine(paths.LogsDirectory, "convert.log"),
                provider.GetRequiredService<ILogger<GgufConverter>>());
        });
        services.AddSingleton(provider => new HfExtraDownloader(provider.GetRequiredService<HuggingFaceClient>()));
        services.AddSingleton(provider => new ModelDownloader(provider.GetRequiredService<HuggingFaceClient>(), provider.GetRequiredService<ModelLibrary>(),
            provider.GetRequiredService<ILogger<ModelDownloader>>(), provider.GetRequiredService<IModelConverter>()));

        // Sprache (M4): Python-Worker für Mikrofon, Whisper und Piper, Wiedergabe mit NAudio.
        services.AddSingleton<VoiceWorker>();
        services.AddSingleton<PcmPlayer>();
        // Stimmen (Bauplan Musik und Stimmen): Chatterbox im eigenen Worker, eigene Stimmen in data/stimmen.
        services.AddSingleton<StimmenWorker>();
        services.AddSingleton(_ => new KiNexus.Core.Voice.VoiceLibrary(Path.Combine(paths.DataDirectory, "stimmen")));
        services.AddSingleton(provider => new SpeechRouter(provider.GetRequiredService<VoiceWorker>(), provider.GetRequiredService<StimmenWorker>(),
            provider.GetRequiredService<KiNexus.Core.Voice.VoiceLibrary>(),
            () => StimmenInstallation.For(paths, paths.Resolve(Settings(provider).Paths.Models)),
            () => Settings(provider).Voice.CloneDevice == ComputeDevice.Cpu ? "cpu" : "cuda",
            provider.GetRequiredService<ILogger<SpeechRouter>>()));

        // Training (M8): Python-Worker mit PyTorch, Log in data/logs/training.log.
        services.AddSingleton(provider => new TrainingWorker(
            provider.GetRequiredService<ProcessSupervisor>(), provider.GetRequiredService<ILogger<TrainingWorker>>(),
            Path.Combine(paths.LogsDirectory, "training.log")));

        // Alternate Launch (M5): Open WebUI im Hintergrund, mit eigenem Job Object. Log in data/logs/open-webui.log.
        services.AddSingleton(provider => new OpenWebUiLauncher(
            provider.GetRequiredService<ProcessSupervisor>(), provider.GetRequiredService<ILogger<OpenWebUiLauncher>>(),
            Path.Combine(paths.LogsDirectory, "open-webui.log"), Path.Combine(paths.DataDirectory, "open-webui.processes")));

        // Video (Bauplan Video, V1): ComfyUI im Hintergrund, erst beim ersten Video gestartet. Log in data/logs/video.log.
        services.AddSingleton(provider =>
        {
            var settings = Settings(provider);
            var options = new ComfyOptions(
                VideoModelsDirectory: Path.Combine(paths.Resolve(settings.Paths.Models), "video"),
                OutputDirectory: Path.Combine(paths.DataDirectory, "videos", "roh"),
                WorkDirectory: Path.Combine(paths.DataDirectory, "comfyui"),
                LogFile: Path.Combine(paths.LogsDirectory, "video.log"),
                ImageModelsDirectory: Path.Combine(paths.Resolve(settings.Paths.Models), "image"),
                MusicModelsDirectory: Path.Combine(paths.Resolve(settings.Paths.Models), "music"),
                Port: settings.Ports.ComfyUi);
            return new ComfyVideoBackend(provider.GetRequiredService<ProcessSupervisor>(), provider.GetRequiredService<ILogger<ComfyVideoBackend>>(),
                ComfyInstallation.For(paths.Resolve(settings.Paths.Engines)), options);
        });
        services.AddSingleton<IVideoBackend>(provider => provider.GetRequiredService<ComfyVideoBackend>());
        services.AddSingleton(provider => new VideoLibrary(Path.Combine(paths.DataDirectory, "videos"), provider.GetRequiredService<ILogger<VideoLibrary>>()));
        services.AddSingleton(provider => new ImageLibrary(Path.Combine(paths.DataDirectory, "images"), provider.GetRequiredService<ILogger<ImageLibrary>>()));

        services.AddSingleton(provider =>
        {
            var settings = Settings(provider);
            var options = new LlamaCppOptions(
                ServerExe: Path.Combine(paths.Resolve(settings.Paths.Engines), "llama.cpp", "llama-server.exe"),
                Port: settings.Ports.LlamaServer,
                LogFile: Path.Combine(paths.LogsDirectory, "llama-server.log"));
            return new LlamaCppBackend(options, paths, provider.GetRequiredService<ProcessSupervisor>(),
                provider.GetRequiredService<ModelLibrary>(), provider.GetRequiredService<ILogger<LlamaCppBackend>>());
        });
        services.AddSingleton(provider => new OllamaBackend(Settings(provider).Ports.Ollama, provider.GetRequiredService<ILogger<OllamaBackend>>()));
        services.AddSingleton<IInferenceBackend>(provider => provider.GetRequiredService<LlamaCppBackend>());
        services.AddSingleton<IInferenceBackend>(provider => provider.GetRequiredService<OllamaBackend>());
        services.AddSingleton<EngineManager>();
    }

    private static void AddChats(ServiceCollection services, AppPaths paths)
    {
        services.AddSingleton<IChatRepository>(provider => new ChatRepository(paths.ChatDatabaseFile, provider.GetRequiredService<ILogger<ChatRepository>>()));
        services.AddSingleton(_ => new AttachmentStore(paths.AttachmentsDirectory));
        AddTools(services, paths);
        services.AddSingleton<ChatService>();
        services.AddSingleton<SystemPromptService>();
        services.AddSingleton(provider => new PromptTemplateStore(Path.Combine(paths.DataDirectory, "prompt-vorlagen.json"),
            provider.GetRequiredService<ILogger<PromptTemplateStore>>()));
        services.AddSingleton<KiReadinessViewModel>();
        services.AddSingleton<ChatSessionViewModel>();
        services.AddSingleton<ChatListViewModel>();
        services.AddSingleton<OpenWebUiViewModel>();
    }

    /// <summary>
    /// Tools für den Chat (Bauplan W1): Websuche, Dateien, Bild. Das Internet gibt es nur in der Websuche,
    /// mit eigenem HttpClient (Weiterleitungen prüft der WebPageReader selbst).
    /// </summary>
    private static void AddTools(ServiceCollection services, AppPaths paths)
    {
        const string userAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36";
        services.AddSingleton(_ =>
        {
            var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
            {
                Timeout = TimeSpan.FromSeconds(20),
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-CH,de;q=0.9,en;q=0.7");
            return new DuckDuckGoSearch(http);
        });
        services.AddSingleton(_ =>
        {
            var http = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            })
            {
                Timeout = TimeSpan.FromSeconds(20),
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-CH,de;q=0.9,en;q=0.7");
            return new WebPageReader(http);
        });
        services.AddSingleton<ITool>(provider =>
        {
            var settings = provider.GetRequiredService<ISettingsService>();
            var duckDuckGo = provider.GetRequiredService<DuckDuckGoSearch>();
            // SearXNG kommt später (Entscheid W1). Bis dahin immer DuckDuckGo.
            return new WebSearchTool(() => duckDuckGo, provider.GetRequiredService<WebPageReader>(), () => settings.Current.Tools.MaxSteps);
        });
        services.AddSingleton<ITool>(provider =>
        {
            var settings = provider.GetRequiredService<ISettingsService>();
            return new FileTool(Path.Combine(paths.DataDirectory, "arbeitsordner"), () => settings.Current.Tools.AllowedFolders,
                () => settings.Current.Tools.MaxSteps);
        });
        // Bild, Video, Szenen: das Studio im Hintergrund, Ergebnisse in den Chat (nicht in die Galerie).
        services.AddSingleton(provider => new StudioRunner(provider.GetRequiredService<IVideoBackend>(), provider.GetRequiredService<EngineManager>(),
            provider.GetRequiredService<AttachmentStore>(), provider.GetRequiredService<ILogger<StudioRunner>>()));
        services.AddSingleton<ITool>(provider =>
        {
            var settings = provider.GetRequiredService<ISettingsService>();
            var library = provider.GetRequiredService<ModelLibrary>();
            var hardware = provider.GetRequiredService<IHardwareDetector>();
            return new ImageTool(provider.GetRequiredService<StudioRunner>(),
                () => ImageModelCatalog.Find(Path.Combine(paths.Resolve(settings.Current.Paths.Models), "image"), library.Scan()),
                () => hardware.Current.NvidiaOnlyReason);
        });
        services.AddSingleton<ITool>(provider => new ImageEditTool(
            provider.GetRequiredService<StudioRunner>(),
            () => provider.GetRequiredService<IHardwareDetector>().Current.NvidiaOnlyReason));
        services.AddSingleton<ITool>(provider =>
        {
            var settings = provider.GetRequiredService<ISettingsService>();
            var library = provider.GetRequiredService<ModelLibrary>();
            var hardware = provider.GetRequiredService<IHardwareDetector>();
            return new VideoTool(provider.GetRequiredService<StudioRunner>(),
                () => VideoModelCatalog.Find(Path.Combine(paths.Resolve(settings.Current.Paths.Models), "video"), library.Scan()),
                () => hardware.Current.NvidiaOnlyReason);
        });
        services.AddSingleton<ITool>(provider =>
        {
            var settings = provider.GetRequiredService<ISettingsService>();
            var library = provider.GetRequiredService<ModelLibrary>();
            var hardware = provider.GetRequiredService<IHardwareDetector>();
            return new SceneTool(provider.GetRequiredService<StudioRunner>(),
                () => VideoModelCatalog.Find(Path.Combine(paths.Resolve(settings.Current.Paths.Models), "video"), library.Scan()),
                () => hardware.Current.NvidiaOnlyReason,
                (clips, output, ct) => SceneComposer.ComposeAsync(ComfyInstallation.For(paths.Resolve(settings.Current.Paths.Engines)),
                    Path.Combine(paths.Root, "python", "video", "szenen_zusammen.py"), clips, output, ct),
                Path.Combine(paths.DataDirectory, "videos", "chat-szenen"));
        });
        services.AddSingleton<ISpeechFiles>(provider => new SpeechFiles(
            () => VoiceInstallation.For(paths, paths.Resolve(Settings(provider).Paths.Models)),
            () => StimmenInstallation.For(paths, paths.Resolve(Settings(provider).Paths.Models)),
            () => Settings(provider).Voice.CloneDevice == ComputeDevice.Cpu ? "cpu" : "cuda",
            provider.GetRequiredService<StimmenWorker>(), provider.GetRequiredService<KiNexus.Core.Voice.VoiceLibrary>()));
        services.AddSingleton<ITool>(provider => new SpeakTool(provider.GetRequiredService<ISpeechFiles>(), provider.GetRequiredService<AttachmentStore>(),
            provider.GetRequiredService<EngineManager>(), () => Settings(provider).Voice.Voice));
        services.AddSingleton<ITool>(provider => new MusicTool(provider.GetRequiredService<StudioRunner>(), provider.GetRequiredService<AttachmentStore>(),
            () => provider.GetRequiredService<IHardwareDetector>().Current.NvidiaOnlyReason));
        // Browser (sichtbares Fenster mit WebView2, eigenes Profil in data\browser).
        services.AddSingleton<IBrowserSession>(provider => new KiNexus.App.Browser.BrowserSession(Path.Combine(paths.DataDirectory, "browser"),
            provider.GetRequiredService<ILogger<KiNexus.App.Browser.BrowserSession>>()));
        services.AddSingleton<ITool>(provider =>
        {
            var engines = provider.GetRequiredService<EngineManager>();
            return new BrowserTool(provider.GetRequiredService<IBrowserSession>(), ki => engines.SupportsImagesAsync(ki, CancellationToken.None),
                () => Settings(provider).Tools.MaxSteps, () => DateTime.Now);
        });
        // PC steuern: Maus, Tastatur und Fenster auf dem echten PC (Win32 + UI Automation). Esc stoppt.
        services.AddSingleton<IDesktopSession, KiNexus.App.Desktop.DesktopSession>();
        services.AddSingleton<ITool>(provider =>
        {
            var engines = provider.GetRequiredService<EngineManager>();
            return new DesktopTool(provider.GetRequiredService<IDesktopSession>(), ki => engines.SupportsImagesAsync(ki, CancellationToken.None),
                () => Settings(provider).Tools.MaxSteps, () => Settings(provider).Tools.DesktopSafeguards);
        });
        // Wissen (Bauplan Module N1): eigene Dokumente durchsuchen, Index in data\wissen.db.
        services.AddSingleton(provider => new LlamaEmbeddingService(() => new EmbeddingOptions(
                ServerExe: Path.Combine(paths.Resolve(Settings(provider).Paths.Engines), "llama.cpp", "llama-server.exe"),
                ModelFolder: Path.Combine(paths.Resolve(Settings(provider).Paths.Models), "wissen"),
                EmbeddingPort: Settings(provider).Ports.KnowledgeEmbedding,
                RerankPort: Settings(provider).Ports.KnowledgeRerank,
                LogFolder: paths.LogsDirectory),
            provider.GetRequiredService<ProcessSupervisor>(), provider.GetRequiredService<ILogger<LlamaEmbeddingService>>()));
        services.AddSingleton(provider => new KnowledgeBase(new KnowledgeStore(Path.Combine(paths.DataDirectory, "wissen.db")),
            provider.GetRequiredService<LlamaEmbeddingService>(), () => Settings(provider).Tools.KnowledgeFolders, provider.GetRequiredService<KiNexus.Core.Ocr.IOcrService>()));
        services.AddSingleton<ITool>(provider => new KnowledgeTool(provider.GetRequiredService<KnowledgeBase>(), () => Settings(provider).Tools.MaxSteps));
        // Texterkennung (Bauplan Module N5): Windows-Texterkennung, auch für gescannte PDFs im Wissen.
        services.AddSingleton<KiNexus.Core.Ocr.IOcrService, KiNexus.Engines.Ocr.WindowsOcrService>();
        services.AddSingleton<ITool>(provider => new OcrTool(provider.GetRequiredService<KiNexus.Core.Ocr.IOcrService>(),
            () => [Path.Combine(paths.DataDirectory, "arbeitsordner"), .. Settings(provider).Tools.AllowedFolders, .. Settings(provider).Tools.KnowledgeFolders],
            () => Settings(provider).Tools.MaxSteps));
        // Agenten-Rezepte (Bauplan W2): mitgelieferte in rezepte\, eigene in data\rezepte\ (gleicher Name ersetzt).
        services.AddSingleton(_ => new RecipeTool(() => [Path.Combine(paths.Root, "rezepte"), Path.Combine(paths.DataDirectory, "rezepte")]));
        services.AddSingleton<ITool>(provider => provider.GetRequiredService<RecipeTool>());
        // MCP-Anschluss: Werkzeuge fremder MCP-Server (stdio oder HTTP), Prozesse enden mit der App.
        services.AddSingleton(provider => new KiNexus.Core.Mcp.McpHub(() => Settings(provider).Tools.McpServers,
            new HttpClient { Timeout = TimeSpan.FromMinutes(5) }));
        services.AddSingleton<ITool>(provider => new McpTool(provider.GetRequiredService<KiNexus.Core.Mcp.McpHub>(), () => Settings(provider).Tools.MaxSteps));
        // Protokoll (Bauplan Module N4): Aufnahme → Transkript mit Sprechern → Zusammenfassung, Ablage in data\protokolle.
        services.AddSingleton(new ProtocolStore(Path.Combine(paths.DataDirectory, "protokolle")));
        services.AddSingleton<IProtocolTranscriber>(provider => new WhisperProtocolTranscriber(
            () => VoiceInstallation.For(paths, paths.Resolve(Settings(provider).Paths.Models)), () => Settings(provider).Voice.WhisperModel,
            provider.GetRequiredService<ProcessSupervisor>(), provider.GetRequiredService<ILogger<WhisperProtocolTranscriber>>()));
        services.AddSingleton(provider => new ProtocolMaker(provider.GetRequiredService<IProtocolTranscriber>(), provider.GetRequiredService<ProtocolStore>()));
        services.AddSingleton<ITool>(provider => new ProtocolTool(provider.GetRequiredService<ProtocolMaker>(), provider.GetRequiredService<ProtocolStore>(),
            () => [Path.Combine(paths.DataDirectory, "arbeitsordner"), .. Settings(provider).Tools.AllowedFolders],
            () => Settings(provider).Tools.MaxSteps));
        // Code ausführen (Bauplan Module N2): Python in python\code\.venv, ein Prozess pro Lauf, Ordner pro Chat in data\code.
        services.AddSingleton<ICodeRunner>(provider => new PythonCodeRunner(Path.Combine(paths.Root, "python", "code"),
            provider.GetRequiredService<ProcessSupervisor>(), provider.GetRequiredService<ILogger<PythonCodeRunner>>()));
        services.AddSingleton<ITool>(provider => new CodeTool(provider.GetRequiredService<ICodeRunner>(), provider.GetRequiredService<AttachmentStore>(),
            Path.Combine(paths.DataDirectory, "code"),
            () => [Path.Combine(paths.DataDirectory, "arbeitsordner"), .. Settings(provider).Tools.AllowedFolders, .. Settings(provider).Tools.KnowledgeFolders],
            () => new CodeToolOptions(Math.Clamp(Settings(provider).Tools.CodeTimeoutSeconds, 5, 600), Settings(provider).Tools.CodeAskBeforeRun),
            () => Settings(provider).Tools.MaxSteps));
        services.AddSingleton<ITool>(_ => new CalculatorTool(() => DateTime.Now));
        services.AddSingleton<ITool>(_ => new MemoryTool(Path.Combine(paths.DataDirectory, "gedaechtnis.md"), () => DateTime.Now));
        services.AddSingleton(provider => new ToolRegistry(provider.GetServices<ITool>()));
    }

    private static AppSettings Settings(IServiceProvider provider) => provider.GetRequiredService<ISettingsService>().Current;
}
