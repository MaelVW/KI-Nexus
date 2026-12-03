# Texterkennung

Text aus Fotos, Scans und Belegen, lokal mit der eingebauten Windows-Texterkennung (`Windows.Media.Ocr`), ohne Download.
Bauplan: [Bauplan-Module.md](Bauplan-Module.md), Etappe N5.

**Braucht:** das Windows-Sprachpaket Deutsch mit „Optische Zeichenerkennung“. Es ist meist schon da. Fehlt es, sagt das Tool, was zu tun ist.

## Im Chat

Tool **Texterkennung** im **+** unter „Sinne und Medien“. Es liest:
- das angehängte Bild oder das letzte Bild im Chat
- Bilder und PDFs im Arbeitsordner, in freigegebenen Ordnern und in Wissensordnern

Beispiele:
- „Was steht auf dem Beleg?“
- „Gib mir Datum, Firma und Betrag als Tabelle.“
- „Lies scan.pdf.“

## Im Wissen

Gescannte PDFs ohne Textebene liest Wissen (N1) jetzt mit Texterkennung ein, Seite für Seite, mit Seitenzahl als Quelle.
Das dauert etwa eine Sekunde pro Seite und passiert nur beim ersten Einlesen.

## Wie es funktioniert

| Was | Womit |
|---|---|
| Bilder | `BitmapDecoder`. Kleine Bilder werden 2× vergrössert, zu grosse verkleinert (`OcrEngine.MaxImageDimension`). |
| PDF-Seiten | `Windows.Data.Pdf`, 2000 Pixel breit gerendert |
| Erkennung | `OcrEngine` Deutsch, sonst die Sprache des Benutzerprofils |

- Dateien: `src/KiNexus.Core/Ocr/IOcrService.cs`, `src/KiNexus.Engines/Ocr/WindowsOcrService.cs`, `src/KiNexus.Core/Tools/OcrTool.cs`.
- Dafür ist das Zielframework jetzt `net10.0-windows10.0.19041.0` (in `Directory.Build.props`). Die App liegt darum in `bin\Release\net10.0-windows10.0.19041.0\`.
- Echter Testlauf: `KINEXUS_OCR_TEST=1`, Test `RealRun_ReadsTextFromRenderedPdfPage`.

## Noch offen (Stufe 2)

Ein genaues OCR-Modell für Handschrift und Tabellen über llama.cpp, z.B. PaddleOCR-VL oder DeepSeek-OCR. Siehe Bauplan.
