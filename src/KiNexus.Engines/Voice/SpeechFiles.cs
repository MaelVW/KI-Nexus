using KiNexus.Core.Tools;
using KiNexus.Core.Voice;

namespace KiNexus.Engines.Voice;

/// <summary>Text in eine Datei sprechen: Piper (kurzer eigener Prozess) oder Chatterbox (Stimmen-Worker). Für das Tool Sprechen.</summary>
public sealed class SpeechFiles(Func<VoiceInstallation> piper, Func<StimmenInstallation> chatterbox, Func<string> device, StimmenWorker worker,
    VoiceLibrary library) : ISpeechFiles
{
    public IReadOnlyList<SpeechVoice> Voices()
    {
        var voices = new List<SpeechVoice>();
        voices.AddRange(library.List().Select(v => new SpeechVoice(VoiceRefs.ForClone(v.Id), v.Name + " (eigene Stimme)")));
        voices.Add(new SpeechVoice(VoiceRefs.ChatterboxDefault, "Chatterbox (eingebaut)"));
        voices.AddRange(piper().Voices().Select(v => new SpeechVoice(v, VoiceInstallation.DisplayName(v))));
        return voices;
    }

    public string? Problem(string voice) => VoiceRefs.IsChatterbox(voice)
        ? chatterbox().Problem()
        : File.Exists(piper().PythonExe) ? null : "Piper ist noch nicht eingerichtet (scripts\\setup-voice.ps1).";

    public bool NeedsGpu(string voice) => VoiceRefs.IsChatterbox(voice) && device() != "cpu";

    public async Task<string> SpeakAsync(string voice, string text, string output, CancellationToken ct)
    {
        if (!VoiceRefs.IsChatterbox(voice))
        {
            return await PiperFileSynth.SynthesizeAsync(piper(), voice, text, output, null, ct).ConfigureAwait(false);
        }

        string? reference = null;
        var (language, exaggeration, cfg) = ("de", 0.5, 0.5);
        if (VoiceRefs.IsClone(voice))
        {
            var own = library.Load(VoiceRefs.CloneId(voice)) ?? throw new InvalidOperationException("Diese eigene Stimme gibt es nicht mehr.");
            reference = library.ReferencePath(own);
            (language, exaggeration, cfg) = (own.Language, own.Exaggeration, own.Cfg);
        }

        await worker.StartAsync(chatterbox(), device(), ct).ConfigureAwait(false);
        var done = await worker.SynthesizeAsync(text, output, reference, language, exaggeration, cfg, ct).ConfigureAwait(false);
        return done.Path;
    }
}
