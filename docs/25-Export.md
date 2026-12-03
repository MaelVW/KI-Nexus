# Export

Einen Chat als **PDF** oder als **Markdown** speichern. In der Chat-Liste links beim Chat auf das Symbol **Exportieren** (Pfeil nach unten).
Bauplan: [Bauplan-Module.md](Bauplan-Module.md), Export.

- **PDF:** zum Lesen und Weitergeben. Bilder sind eingebettet, das Nachdenken der KI nicht. Videos und Ton gehen nur im Markdown-Export mit.
- **Markdown (mit Medienordner):** die Datei `<name>.md` und daneben der Ordner `<name>_medien` mit allen Bildern, Videos (mit Vorschaubild) und Tonaufnahmen, relativ verlinkt. Das Nachdenken steht als Zitat drin.
- Beide: Titel, Datum, KI, jede Nachricht mit Zeit, Tool-Läufe als kurze Zeile. Der System-Prompt kommt nicht mit.
- Fehlt eine Datei (z.B. gelöscht), meldet der Export das am Ende.

Wie es funktioniert: `KiNexus.Core/Chats/ChatExporter.cs` schreibt das Markdown und sammelt die Medien.
Für das PDF macht `ChatPdfPrinter` (App) daraus HTML (Markdig, ohne rohes HTML) und druckt es in einem unsichtbaren WebView2 als PDF (ohne Skripte, lädt nur Dateien aus dem Export-Ordner). Die Zwischendateien liegen in `%TEMP%\KiNexus\export` und werden danach gelöscht.

Test: `ChatExporterTests`. Geprüft in der App: Chat → PDF (61 KB) über den Speichern-Dialog.
