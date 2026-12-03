# Protokoll

Aus einer Aufnahme (wav, mp3, m4a, mp4 …) wird ein Transkript mit Sprechern und ein Protokoll: Überblick, Entscheidungen, Aufgaben, offene Fragen.
Bauplan: [Bauplan-Module.md](Bauplan-Module.md), Etappe N4. Alles läuft lokal.

**Wichtig:** Vor jeder Aufnahme müssen alle Anwesenden einverstanden sein.

## Einrichten

1. Sprache, falls noch nicht da: `.\scripts\setup-voice.ps1` (Whisper).
2. Sprecher trennen: `.\scripts\setup-protokoll.ps1`
   - installiert sherpa-onnx (Apache 2.0) in `python\.venv`
   - lädt nach `models\voice\sprecher` (ca. 45 MB, mit Prüfsumme):
     - pyannote segmentation 3.0 (MIT)
     - 3D-Speaker ERes2Net (Apache 2.0)

Ohne Schritt 2 geht es auch, dann steht alles unter „Sprecher 1“.

## Im Chat

Tool **Protokoll** im **+** unter „Gedächtnis“.
- Die Aufnahme muss im Arbeitsordner (`data\arbeitsordner`) oder in einem freigegebenen Ordner liegen.
- Beispiele:
  - „Mach ein Protokoll aus sitzung.mp3, wir waren zu dritt.“
  - „Welche Aufgaben hat Anna aus der Teamsitzung?“

## Ablage

`data\protokolle\<datum>-<titel>\`:
- `aufnahme.*`: Kopie der Aufnahme
- `transkript.md`: mit Zeitmarken und Sprechern
- `protokoll.md`
- `protokoll.json`: die Quelle, daraus werden die .md-Dateien neu geschrieben, z.B. nach dem Umbenennen von Sprechern

## Wie es funktioniert

| Schritt | Womit |
|---|---|
| Ton lesen | PyAV, 16 kHz mono |
| Transkript | faster-whisper (Modell aus den Spracheinstellungen), Wort-Zeitstempel, Grafikkarte oder Prozessor |
| Sprecher | sherpa-onnx: Segmentierung und Stimmen-Vergleich, Anzahl automatisch oder vorgegeben |
| Zusammenführen | jedes Wort bekommt den Sprecher, der in seiner Mitte spricht (`ProtocolTranscript.Merge`) |
| Protokoll | die KI des Chats mit fester Vorlage; lange Transkripte in Teilen, danach zusammengeführt (`ProtocolMaker`) |

Dateien:
- `python/voice/protokoll.py`
- `src/KiNexus.Engines/Voice/WhisperProtocolTranscriber.cs`
- `src/KiNexus.Core/Protocols/*`
- `src/KiNexus.Core/Tools/ProtocolTool.cs`

## Noch offen (N4 Teil 2)

Im Mixer ein Teil **Protokoll**:
- Aufnehmen mit Pegel und Pause, oder Datei wählen
- Fortschritt
- Sprecher umbenennen (`ProtocolStore.RenameSpeakers` gibt es schon)
- Anzeigen, kopieren, „In den Chat“
