# Musik

Im Tab **Mixer** (`Strg + 7`, Symbol: Kopfhörer um ein Mikrofon) gibt es oben **Stimmen | Musik**. Stimmen: [16-Stimmen.md](16-Stimmen.md).
Bauplan: [Bauplan-Musik-und-Stimmen.md](Bauplan-Musik-und-Stimmen.md).

## Einrichten

Musik läuft über dasselbe ComfyUI wie das Studio (`scripts\setup-video.ps1` muss schon gelaufen sein). Dazu das Modell:

```powershell
.\scripts\setup-video.ps1 -Music
```

ACE-Step 1.5 Turbo (Apache 2.0) von `Comfy-Org/ace_step_1.5_ComfyUI_files`, mit Prüfsummen, nach `models\music`:

| Datei | Ordner | Grösse | Wofür |
|---|---|---|---|
| `acestep_v1.5_turbo.safetensors` | diffusion_models | 4.8 GB | das Musikmodell (8 Schritte) |
| `qwen_0.6b_ace15.safetensors` | text_encoders | 1.2 GB | liest Stil und Text |
| `qwen_1.7b_ace15.safetensors` | text_encoders | 3.7 GB | Planer: entwirft Melodie und Gesang vorab. Kleiner als das 4B der ComfyUI-Vorlage, passt besser zu 8 GB |
| `ace_1.5_vae.safetensors` | vae | 0.3 GB | macht daraus Klang |

## Weitere Modelle und LoRAs (Hugging Face)

Create-Hub → Hugging Face → Filter **„Musik und LoRAs (ACE-Step, Mixer)“**, z.B. „ace-step“ oder „ace-step lora“ suchen.

- Grosse safetensors (ab 2 GB) gelten als ganzes Musikmodell → `models\music\diffusion_models`.
- Kleine (oder mit „lora“/„adapter“ im Namen) als LoRA → `models\music\loras` (mit dem Namen des Repositorys davor).
- Text-Encoder, VAE und GGUF-Dateien (für andere Programme) werden nicht angeboten.
- Im Mixer → Musik: **Modell** und **LoRA (Stil)** wählen, die Stärke mit dem Regler (0.2 bis 1.5).
- Nur ACE-Step 1.5 passt. LoRAs sind ein Versuch: Kennt ComfyUI das Format nicht, klingt es wie ohne LoRA (Hinweis im `data\logs\video.log`).

## Bedienung

1. **Idee** kurz auf Deutsch, dann „Lied schreiben lassen“: Die KI aus der Kopfleiste schreibt Titel, Stil, Tempo, Tonart und Liedtext. Schalter „Ohne Gesang“ für Instrumentals.
2. **Stil und Text** anpassen. Stil: englische Stichworte (Genre, Instrumente, Stimme wie `female vocals`, Stimmung). Text mit `[verse]`, `[chorus]`, `[bridge]`, `[outro]`.
3. **Einstellungen**: Länge (30 s bis 4 min), Tempo (BPM), Tonart, Sprache des Gesangs, Seed (leer = zufällig).
4. **Musik erzeugen**. Das Chat-Modell wird vorher entladen (Rückfrage), danach gibt ComfyUI den Speicher frei.

Fertige Stücke liegen in `data\musik` (MP3 und daneben eine JSON-Datei mit allen Angaben). „Übernehmen“ trägt Stil, Text und Seed wieder ein: gleicher Seed = gleiches Stück, Seed leeren = neue Fassung.

Im Chat macht das Tool **Musik** dasselbe: Die KI schreibt Stil und Text, das Lied kommt als Audio in den Chat (nicht in `data\musik`). Änderungswünsche wie „schneller“ oder „ohne Gesang“ passen das letzte Lied an.

## Messung M-0 (1. Dezember 2026, RTX 5070 Laptop, 8 GB)

| Stück | Länge | Zeit (mit Laden) |
|---|---|---|
| Deutsches Pop-Lied mit Gesang | 45 s | 14 s |
| Lofi-Instrumental | 30 s | 10 s |

- ComfyUI 0.43 kann ACE-Step 1.5 ohne Zusätze (Knoten `TextEncodeAceStepAudio1.5`, `EmptyAceStep1.5LatentAudio`).
- Text und Musikmodell werden je mit ca. 4.6 GB in den Grafikspeicher geladen (nacheinander).
- Die Probestücke liegen in `data\musik` (`…test-m0-…`). Wie sie klingen, hört Mael selbst.
- Testskript: `python\video\m0_musik_test.py`.

## Technik

- Vorlage `src\KiNexus.Engines\Video\Workflows\ace-step15-musik.json` (wie „Text to Audio (ACE-Step 1.5)“ aus ComfyUI), gespeichert als MP3 (V0).
- `MusicRequest`, `MusicModelSet`, `MusicLibrary`, `MusicLyricsWriter` (Core), `IVideoBackend.GenerateMusicAsync` (ComfyUI).
- ComfyUI bekommt `models\music` als dritten Eintrag (`kinexus_musik`) in `kinexus-paths.yaml`.
