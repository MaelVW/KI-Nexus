using System.Diagnostics;
using System.Globalization;
using System.Text;
using NAudio.Wave;

namespace KiNexus.Engines.Voice;

/// <summary>Piper in eine WAV-Datei sprechen lassen (Stimmen-Tab, Tool sprechen). Eigener kurzer Prozess, der Sprach-Worker bleibt frei.</summary>
public static class PiperFileSynth
{
    public static async Task<string> SynthesizeAsync(VoiceInstallation installation, string voice, string text, string output, double? lengthScale,
        CancellationToken ct)
    {
        if (!File.Exists(installation.PythonExe))
        {
            throw new InvalidOperationException("Piper ist noch nicht eingerichtet (scripts\\setup-voice.ps1).");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var info = new ProcessStartInfo(installation.PythonExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in new[] { "-I", "-m", "piper", "-m", installation.VoicePath(voice), "-f", output })
        {
            info.ArgumentList.Add(argument);
        }

        if (VoiceInstallation.SpeakerId(voice) is int speaker)
        {
            info.ArgumentList.Add("-s");
            info.ArgumentList.Add(speaker.ToString(CultureInfo.InvariantCulture));
        }

        if (lengthScale is double scale)
        {
            info.ArgumentList.Add("--length-scale");
            info.ArgumentList.Add(scale.ToString(CultureInfo.InvariantCulture));
        }

        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Python liess sich nicht starten.");
        // Piper liest Zeile für Zeile. Absätze bleiben Absätze, aber alles kommt in eine Datei.
        await process.StandardInput.WriteAsync(text.Replace("\r", "", StringComparison.Ordinal).Replace('\n', ' ').AsMemory(), ct).ConfigureAwait(false);
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        if (process.ExitCode != 0 || !File.Exists(output))
        {
            var error = (await errors.ConfigureAwait(false)).Trim();
            throw new InvalidOperationException("Piper konnte den Text nicht sprechen: " + (error.Length > 300 ? error[^300..] : error));
        }

        return output;
    }
}

/// <summary>Nimmt vom Mikrofon auf (Stimme anlegen). 24 kHz mono 16 Bit, wie Chatterbox rechnet.</summary>
public sealed class VoiceRecorder : IDisposable
{
    public const int SampleRate = 24000;

    private WaveInEvent? _input;
    private WaveFileWriter? _writer;
    private readonly Stopwatch _clock = new();

    /// <summary>Lautstärke 0 bis 1 (für die Anzeige), nicht im UI-Thread.</summary>
    public event Action<double>? Level;

    public bool IsRecording => _input is not null;

    public TimeSpan Elapsed => _clock.Elapsed;

    public string? File { get; private set; }

    /// <summary>Pausiert: Das Mikrofon bleibt offen, aber nichts kommt in die Datei, die Zeit steht.</summary>
    public bool IsPaused { get; private set; }

    public void Pause()
    {
        if (_input is not null && !IsPaused)
        {
            IsPaused = true;
            _clock.Stop();
        }
    }

    public void Resume()
    {
        if (_input is not null && IsPaused)
        {
            IsPaused = false;
            _clock.Start();
        }
    }

    public void Start(string file, int? device = null)
    {
        Stop();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File = file;
        _input = new WaveInEvent { WaveFormat = new WaveFormat(SampleRate, 16, 1), BufferMilliseconds = 100, DeviceNumber = device ?? 0 };
        _writer = new WaveFileWriter(file, _input.WaveFormat);
        IsPaused = false;
        _input.DataAvailable += (_, e) =>
        {
            if (IsPaused)
            {
                Level?.Invoke(0);
                return;
            }

            _writer?.Write(e.Buffer, 0, e.BytesRecorded);
            var peak = 0;
            for (var i = 0; i + 1 < e.BytesRecorded; i += 2)
            {
                peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(e.Buffer, i)));
            }

            Level?.Invoke(peak / 32768.0);
        };
        _clock.Restart();
        _input.StartRecording();
    }

    /// <summary>Hält an und schliesst die Datei. Gibt den Pfad zurück (oder null, wenn nichts lief).</summary>
    public string? Stop()
    {
        if (_input is null)
        {
            return null;
        }

        _input.StopRecording();
        _input.Dispose();
        _input = null;
        _writer?.Dispose();
        _writer = null;
        _clock.Stop();
        return File;
    }

    public void Dispose() => Stop();
}
