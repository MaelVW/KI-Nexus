# Bildbearbeitung

Hintergrund entfernen, 2× oder 4× hochskalieren und Stellen ersetzen (Inpainting). Im **Studio → Bearbeiten** und im Chat als Tool **Bild bearbeiten**. Das Original bleibt immer erhalten.
Braucht NVIDIA (wie Bild und Video). Bauplan: [Bauplan-Module.md](Bauplan-Module.md), Etappe N3. Bilder allgemein: [11-Bild.md](11-Bild.md).

## Einrichten

```powershell
.\scripts\setup-video.ps1 -ImageTools
```

- **BiRefNet** (MIT, ca. 0.42 GB) nach `models\image\background_removal` für den Hintergrund.
- **Real-ESRGAN x4** (BSD-3-Clause, ca. 0.07 GB) nach `models\image\upscale_models` fürs Hochskalieren.
- Beide mit Prüfsumme. Für **Stellen ersetzen** braucht es zusätzlich ein Bildmodell (`-Images`, FLUX.2 klein).
- Fehler: Code [KN-520](13-Fehlercodes.md#kn-520). Fehlt etwas, bietet das Studio die Einrichtung selbst an.

## Studio → Bearbeiten

1. Modus **Bearbeiten** wählen oder in der Galerie bei einem Bild „Bild bearbeiten“.
2. **Aktion:** Hintergrund entfernen, 2× hochskalieren, 4× hochskalieren oder Stellen ersetzen.
3. **Ausgangsbild:** „Bild wählen …“ oder aus der Galerie übernommen.
4. **Stellen ersetzen:** rechts über das Bild malen (Pinselgrösse, Radierer, „Maske löschen“) und beschreiben, was dort hin soll, z.B. „ein Sonnenuntergang mit orangen Wolken“.
5. „Bild bearbeiten“. Der Auftrag läuft über die Warteschlange des Studios, das Ergebnis kommt in die Galerie (Vorlage daneben als `<id>_vorlage.*`).

## 3D aus Bild

Studio → Bearbeiten → Aktion **3D-Modell erzeugen**.
- Aus einem Bild entsteht ein 3D-Modell als `.glb`, für Blender oder den 3D-Viewer von Windows.
- In der Vorschau dreht sich das Modell langsam um sich selbst. Mit der Maus ziehen dreht es von Hand, loslassen und es dreht weiter. „3D-Modell öffnen“ öffnet die `.glb` (z.B. im 3D-Viewer von Windows).
- Ist die Hintergrundentfernung eingerichtet, wird das Objekt zuerst freigestellt und auf Weiss gesetzt. Das gibt sauberere Formen.
- Am besten: ein einzelnes Objekt, ganz im Bild, gut beleuchtet.
- **Mehrere Ansichten** (genauer, z.B. für echte Gegenstände): unter „Weitere Ansichten“ Fotos von links, hinten und rechts dazu (je freiwillig, das Ausgangsbild ist vorne). Dann rechnet Hunyuan3D-2mv statt dem Mini-Modell. Einrichten: `.\scripts\setup-video.ps1 -Model3DMulti` (ca. 4.9 GB, gleiche Lizenz). Gemessen: 69 s statt 43 s.

Einrichten: `.\scripts\setup-video.ps1 -Model3D` (Hunyuan3D-2mini, ca. 3.6 GB, mit Prüfsumme, nach `models\image\checkpoints`).

**Lizenz:** Tencent Hunyuan Community License. Die Nutzung ist in der **EU, in Grossbritannien und in Südkorea nicht erlaubt**. In der Schweiz ist sie erlaubt. Das Setup-Skript fragt deshalb vor dem Laden im Terminal nach (JA tippen); ohne Bestätigung lädt es die 3D-Modelle nicht. Für Abläufe ohne Terminal: Schalter `-TencentLizenzOk`.

Gemessen (RTX 5070 Laptop): Apfel 768×768 → `.glb` 9.3 MB in 47 s. Nur die Form, ohne Farbe/Textur.
Ablauf: `ComfyWorkflowBuilder.Build3D` mit `bild-zu-3d.json`. Echter Test: `RealRun_Creates3DModelFromImage` (`KINEXUS_VIDEO_TEST=1`).

## Im Chat

Tool **Bild bearbeiten** im **+** unter „Sinne und Medien“. Es nimmt das angehängte Bild oder sonst das **letzte Bild im Chat**, egal welches Tool es gemacht hat. Videos und ihre Vorschaubilder zählen nicht.
Vor dem Start fragt es nach. Stellen ersetzen geht nur im Studio, weil man dort die Maske malt.

## Wie es funktioniert

| Aktion | ComfyUI-Knoten (alle eingebaut ab v0.43) | Ergebnis |
|---|---|---|
| Hintergrund entfernen | `LoadBackgroundRemovalModel` → `RemoveBackground` → `InvertMask` → `JoinImageWithAlpha` | PNG mit Transparenz |
| 4× | `UpscaleModelLoader` → `ImageUpscaleWithModel` → Transparenz des Originals wieder anhängen | PNG, 4-fache Grösse |
| 2× | wie 4×, danach `ImageScaleBy` 0.5 (lanczos), schärfer als direkt 2× | PNG, doppelte Grösse |
| Stellen ersetzen | Bildmodell rechnet nur unter der Maske neu (`SetLatentNoiseMask`), in einer Grösse mit gleichem Seitenverhältnis (lange Seite bis 1536). Danach auf Originalgrösse gebracht und nur unter der leicht vergrösserten, weichen Maske ins Original gesetzt (`GrowMask`, `ImageCompositeMasked`) | Originalgrösse, Rest Pixel für Pixel unverändert |

Vorlagen: `src/KiNexus.Engines/Video/Workflows/bild-hintergrund-entfernen.json`, `bild-hochskalieren.json`. Stellen ersetzen baut `ComfyWorkflowBuilder.BuildInpaint` aus der Bildvorlage.
Ablage: Bearbeitungen in `data\images\bearbeitung\hintergrund`, `…\hochskaliert` und `…\ersetzt`, 3D-Modelle in `data\images\3d`. Im Privatordner gleich (`data\images\privat\bearbeitung\…`, `…\privat\3d`). Filme aus Szenen liegen in `data\videos\szenen` (privat: `data\videos\privat\szenen`). Ältere Einträge werden beim Start einmal dorthin verschoben.
Gemalte Masken liegen bis zum Ende ihres Auftrags in `%TEMP%\KiNexus\masken` und werden danach gelöscht.

## Messwerte (RTX 5070 Laptop, 8 GB)

| Was | Zeit | Geprüft |
|---|---|---|
| Hintergrund entfernen, 768×512 | 1.2 s | Apfel deckend, Hintergrund durchsichtig (92 % der Fläche) |
| 2× hochskalieren mit Transparenz | 3.0 s | 1536×1024, Transparenz bleibt |
| Stellen ersetzen (Himmel), FLUX.2 klein | 8.2 s | ausserhalb der Maske Abweichung 0 |

Echter Testlauf ohne App: `KINEXUS_VIDEO_TEST=1` und dann `KiNexus.Engines.Tests.exe -method "*RealRun_EditsAnImageAllThreeWays*"`.
