# Stimmen

Im Tab **Mixer** (`Strg + 7`) → **Stimmen**: Text sprechen lassen, eigene Stimmen anlegen (Klonen) und einer KI eine Stimme geben. Musik: [17-Musik.md](17-Musik.md).
Bauplan: [Bauplan-Musik-und-Stimmen.md](Bauplan-Musik-und-Stimmen.md).

## Einrichten

```powershell
.\scripts\setup-stimmen.ps1
```

- Python-Umgebung `python\stimmen\.venv` mit PyTorch 2.11 (CUDA 13.0) und Chatterbox, ca. 2.5 GB.
- Modell Chatterbox Multilingual v3 (Resemble AI, MIT) nach `models\voice\chatterbox`, ca. 3.2 GB.
- Fehler: Code [KN-530](13-Fehlercodes.md#kn-530).
- Piper-Stimmen (aus `scripts\setup-voice.ps1`) gehen auch ohne diese Einrichtung.
- **Weitere Piper-Stimmen:** Create-Hub → Hugging Face → Filter „Stimmen (Piper, Mixer)“, z.B. „german“ suchen. Jede `.onnx` mit `.onnx.json` lässt sich laden und steht danach im Mixer und in den Feineinstellungen.

## Was der Tab kann

| Teil | Was |
|---|---|
| Sprechen lassen | Text, Stimme (eigene, Chatterbox, Piper), bei Chatterbox Gefühl und Tempo. Ergebnis als WAV in `data\stimmen\_ausgaben`, wird gleich abgespielt |
| Eigene Stimme anlegen | Name, Aufnahme vom Mikrofon (bis 30 s) oder eine Audiodatei (wav, mp3, flac, ogg, m4a), Häkchen „eigene Stimme oder Zustimmung der Person“ (Pflicht). Danach eine Hörprobe |
| Deine Stimmen | Vorlage anhören, Hörprobe, löschen. Jede Stimme liegt in `data\stimmen\<name>\` (stimme.json und die Vorlage) |
| Einer KI geben | Die gewählte Stimme spricht dann im Gespräch-Stil, im Fun-Tab und beim Tool Sprechen. Auch in den Feineinstellungen der KI wählbar |
| Grafikkarte an/aus | An: schnell, ca. 4 GB Grafikspeicher. Aus: auf dem Prozessor, langsam, der Grafikspeicher bleibt frei |

Alles, was Chatterbox spricht, trägt ein unhörbares Wasserzeichen (Perth von Resemble AI). So lässt sich erkennen, dass es künstlich ist.

## Wie es zusammenhängt

- `python\stimmen\worker.py`: Chatterbox als Hilfsprozess (JSON Lines wie der Sprach-Worker). Befehle `configure`, `voice`, `speak` (Satz als PCM für den Lautsprecher), `synthesize` (Datei), `stop_speaking`.
- `StimmenWorker` (Engines): startet und steuert ihn. Log in `data\logs\stimmen.log`.
- `SpeechRouter` (Engines): Gespräch-Stil und Fun-Tab sprechen darüber. Eigene Stimme → Chatterbox, sonst Piper. Zuhören (Whisper) bleibt beim Sprach-Worker.
- `VoiceLibrary` (Core): eigene Stimmen. Verweise: Piper-Name, `chatterbox` oder `stimme:<id>` (gespeichert im KI-Profil unter `voice.voice`).
- Tool **Sprechen** im Chat: liest einen Text mit der Stimme der KI (oder einer gewählten) und legt die Aufnahme in den Chat.

## Messung S-0 (1. Dezember 2026, RTX 5070 Laptop, 8 GB)

| Was | Ergebnis |
|---|---|
| PyTorch | 2.11.0+cu130 (Chatterbox verlangt 2.6, das kennt Blackwell nicht; mit 2.11 läuft es) |
| Laden | 9.8 s (Modell), dazu ca. 20 s Python-Start beim ersten Mal |
| Grafikspeicher | 3.8 GB höchstens |
| Erster Satz | 13 s (Aufwärmen) |
| Danach | etwa Echtzeit: 3.5 s Rechnen für 4 s Sprache (RTF 0.9 bis 1.3) |
| Stimme klonen | 2 s zum Einlesen der Vorlage, danach gleich schnell |
| Hörproben | `data\stimmen\_ausgaben\…test-s0-*.wav` (Standardstimme und Klon einer Piper-Stimme) |

Wie gut Deutsch und der Klon klingen, hört Mael selbst (Abnahme).

Grenzen:

- Chat-KI und Chatterbox zusammen auf 8 GB: im Gespräch mit eigener Stimme wird es eng. Hilft: kleinere KI, kleinerer Kontext oder Chatterbox auf dem Prozessor.
- Der Stimmen-Tab fragt vor dem Sprechen auf der Grafikkarte, ob das Chat-Modell entladen werden soll.
