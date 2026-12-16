# Changelog

Alle wichtigen Änderungen an KI-Nexus stehen hier.
Format nach [Keep a Changelog](https://keepachangelog.com/de/1.1.0/), Versionen nach [Semantic Versioning](https://semver.org/lang/de/).
Version 1.0.0 = Meilensteine M0 bis M4.

## [Unveröffentlicht]

## [1.23.0] – 2026-12-16 – Erweiterungen (Elios) und Arena im Battlebots-Look

### Neu
- **Erweiterungen (Elios, Art „tab“):** KI-Nexus liest beim Start `mods\*\mod.json` (Format 1) und zeigt jede gültige Erweiterung als eigenen Reiter mit Name und Symbol. Die Seite läuft in WebView2, sieht nur ihren Ordner; KI, Netz und Dateien nur mit dem Recht in `mod.json`. Fehlerhafte Erweiterungen werden übersprungen und nach dem Start gemeldet. Anleitung `docs/modding.md`, Beispiel `beispiel-mod/` (Notizen). Getestet: Lader mit Unit-Tests (gültig, 8 Fehlerfälle, `mods.aus`, Einstellungen, Pfade). In der App: Notizen-Reiter mit Symbol, Einstellungen, Speichern über Neustart, KI-Zusammenfassung. Eine Test-Erweiterung ohne Rechte: fetch gesperrt, KI verweigert, fremder Ordner und `mod.json` verweigert. Hinweis bei kaputter Erweiterung erscheint. Behoben: Bei zwei Erweiterungen zeigte der zweite Reiter die Seite des ersten.
- **Arena im Battlebots-Look:** Stahlplatten mit Warnstreifen, Anzeigetafel mit roter Uhr und segmentierten Lebensbalken, kantige Knöpfe, Siegerbanner, „Garage“ statt „Vorbereitung“. Schrift Bahnschrift, eigenes Orange statt der App-Akzentfarbe. Während des Kampfs ist die Garage ausgeblendet.
- **Selbst steuern in Third Person:** Wer seinen Bot selbst lenkt, sitzt mit der Kamera knapp hinter ihm (bleibt in der Arena, auch wenn der Bot hochkant steht).

### Behoben
- **Tastatur beim Selbststeuern:** Klick in die Arena holt die Tastatur aus KI-Nexus in die Seite, beim Kampfstart automatisch. Die Leertaste drückt keinen Knopf mehr nochmals, Knöpfe behalten nach dem Klick keinen Fokus, und im Namens-/Codefeld kann man W, A, S, D wieder tippen.
- **KI baut keinen gültigen Bot:** Mit dem grösseren Katalog verrechnete sich Qwen3 1.7B beim Budget (in einem Test 13 ungültige Versuche). Jetzt: Beispiel-Bot mit Punkte-Rechnung in der Anleitung, der Grund steht im Fortschritt, und ab dem 3. Versuch repariert der Code selbst (unbekannte Teile, Regeln, Budget/Gewicht durch günstigere Nebenteile; die Waffe bleibt). Getestet in der App: Bot in 3 Versuchen/26 s gebaut, Kampf mit KI-Taktik gegen den Roten Keil gewonnen.

## [1.22.0] – 2026-12-11 – Arena: neue Waffen und Modelle, Gefahren, Kameras, Sound, Replays

### Wichtig für Mitspieler
- Neuer Teile-Katalog: Netzspiel nur, wenn alle 1.22.0 haben.


### Neu
- **Arena (A6): Feinschliff.** Gefahren: zwei Bodensägen fahren alle 20 s für 4 s aus (ab Sekunde 10), ein Arena-Hammer an der Bande schlägt zu, wenn ein Bot in seinem Feld steht (beides nach festem Zeitplan, im Netz gleich). Kameras: Übersicht, Verfolger (hinter deinem Bot), Frei, Kino (Taste C). Sound direkt im Browser erzeugt: Motoren nach Tempo, Treffer, Hammer, Säge, Flammen, Grube, Jubel beim K.O.; Lautstärke-Regler. Replays: nach dem Kampf speichern (`data\arena\replays`), Liste, abspielen, „Importieren“ für Dateien von Freunden, Ordner öffnen. Zuschauen im Netzspiel ohne eigenen Bot. Getestet: Determinismus, in der App Replay gespeichert und gleich abgespielt (Prüfsumme 46c59704), Zuschauer per Test-Gast im Heimnetz identisch (715b8b4a), Kameras im Vorschau-Browser. Sound nur ohne Fehler geprüft, nicht angehört.
- **Arena: viel mehr Teile und schönere Bots.** Neue Waffen: Doppelsäge, Trommel, Vertikalscheibe, Axt, Flammenwerfer (Gegner brennt nach), Quetschzange (packt zu, zieht heran), Hebegabel. Neu: Kettenantrieb und Rammsporne (neue Teile-Art „zusatz“, alte Baupläne bleiben gültig). Alle Teile neu in Blender modelliert: Rümpfe mit eingelassenen Platten, Schrauben, Scheinwerfern, Rücklicht und Lüftungsschlitzen, Reifen mit Profil und Felgen, Ketten, Sägeblätter mit Zähnen, Zahntrommel, Flipper mit Warnstreifen. Lackierte Teile in der Bot-Farbe. Flammen aus der Düse, brennende Gegner, neue Animationen (Zange, Gabel, Trommel). 14 Vorlage-Bots (neu: Feuerteufel, Trommelwirbel, Kopfstand, Kneifzange, Gabelstapler, Holzfäller, Doppelte Lotte, Rammbock). Erste Feinabstimmung nach einem Turnier jeder gegen jeden. Getestet: Determinismus (auch alle 14 Bots gleichzeitig), C# und Seite rechnen Punkte und Masse gleich, Ansicht im Vorschau-Browser. Achtung: Neuer Katalog = Netzspiel nur mit gleicher Version.
- **Installieren auf eine andere Festplatte:** Mit `-Path "D:\KI-Nexus"` legt der Installer jetzt auch die Zwischenspeicher für Python-Pakete (uv, mit PyTorch mehrere GB) und NuGet auf dieses Laufwerk (`D:\KI-Nexus-Cache`), wenn es nicht das Windows-Laufwerk ist und die Variablen noch nicht gesetzt sind. Befehl dafür im README. Getestet: Syntax und Logik (mit Prozess-Variablen), nicht eine ganze Installation auf einem zweiten Laufwerk.

## [1.21.0] – 2026-12-11 – Arena: KI-Taktik, Heimnetz, Internet, Rangliste

### Wichtig für Mitspieler
- **Internet-Spiel:** In den Einstellungen (Tools im Chat → Arena) als Server eintragen: `https://battlebot-fight.kinexus-arena-relay.workers.dev`. Für das Heimnetz KI-Nexus in der Firewall im privaten Netz erlauben.


### Neu
- **Arena (A2): Steuerung im Kampf.** Pro Bot einstellbar: Regeln, **KI-Taktik (live)** oder **Ich** (W/A/S/D oder Pfeile, Leertaste = Waffe). Die KI bekommt alle 3 Sekunden einen Lagebericht und wählt eine Taktik (angreifen, zurückziehen, umkreisen, zur Mitte, weg von der Grube, warten, Regeln) mit Tempo und einem Spruch, der unter dem Namen steht. Antwortet sie nicht in 6 Sekunden, bleibt die alte Taktik; der Kampf wartet nie.
- **Arena (A5): Rangliste.** Jeder PC hat ein eigenes Schlüsselpaar (ECDSA P-256, kein Passwort), angemeldet wird mit dem Namen aus „Heimnetz“. Nach einem Netzkampf mit mindestens zwei Menschen unterschreiben alle dasselbe Ergebnis (Plätze, Prüfsumme); erst wenn alle Unterschriften stimmen, trägt der Server es ein, und jedes Match nur einmal. Elo (Start 1000, K 32, jeder gegen jeden paarweise, Team-Kollegen nicht gegeneinander). Ranglisten „Gleiches Modell“ und „Ranked“ (freie Matches), je Saison (Monat) und aller Zeiten, Knopf „Rangliste“ in der Arena. Kämpfe gegen einfache Bots zählen nicht. Server: Durable Object im Worker bzw. JSON-Datei im Docker-Volume.
- **Arena (A4): Internet.** „Im Internet eröffnen“ gibt einen Raum-Code (6 Zeichen), Freunde treten mit „Mit Code beitreten“ bei. Vermittlungsserver in `server/arena-relay`: Cloudflare Worker (Durable Object pro Raum) und derselbe Raum-Kern als Node-Server mit Dockerfile für Unraid. Er leitet nur weiter und speichert nichts (höchstens 4 Spieler, 64 KB pro Nachricht, 120 Nachrichten pro Sekunde). Server-Adressen in den Einstellungen (Tools im Chat → Arena), der Reihe nach probiert. Bei vier Bots stehen die Lebensanzeigen jetzt rechts vom Vorbereitungs-Panel.
- **Arena (A3): Heimnetz.** Raum eröffnen oder Räume suchen (UDP-Meldung im Heimnetz, Port 47820), beitreten per TCP (Port 47821). Lobby mit 1 gegen 1, 2 gegen 2 und jeder gegen jeden (4); freie Plätze bekommen einfache Bots. Jeder baut und lenkt seinen Bot auf dem eigenen PC (auch KI-Taktik mit der eigenen KI). Lockstep: Der Host plant jede Eingabe für einen festen Tick und gibt den Takt vor, alle rechnen denselben Kampf; jede Sekunde wird die Prüfsumme verglichen, bei Abweichung bricht der Kampf ab. Gleiche Version wird geprüft (Fingerabdruck des Katalogs). Übers Netz gehen nur Name, Bot-Bauplan, Eingaben und Prüfsummen. Teams in der Simulation.
- **Replay mit Eingaben:** Alle Eingaben (KI und Mensch) gelten ab einem festen Tick und werden mitgeschrieben. Das Replay spielt sie genau gleich ab (Grundlage fürs Netzspiel).

### Getestet
- A5: `node server/arena-relay/test-rangliste.mjs` (Anmeldung, Namen, Unterschriften, Elo, doppelt, ohne zwei Menschen). In der App: Internet-Raum über lokalen Server, Test-Gast angemeldet und unterschrieben, Ergebnis eingetragen (Testgast 1016, Claude-Test 984), Ranglisten-Ansicht geprüft. Nicht geprüft: auf dem echten Cloudflare Worker.
- A4: Raum-Kern-Test (`node server/arena-relay/test-raum.mjs`), C#-Test gegen den lokalen Server (`KINEXUS_ARENA_RELAY`, inkl. toter erster Server und falscher Code). In der App: Raum im Internet über den lokalen Node-Server eröffnet, Test-Gast per Code beigetreten, jeder gegen jeden mit 4 Bots identisch (Prüfsumme 191ea4ee). Nicht geprüft: echter Cloudflare Worker (noch nicht hochgeladen), Docker auf Unraid.
- A3: Node-Test Host + Spieler mit 2 bis 9 Bildern Verzögerung (gleich, fremde Eingabe abgewiesen), C#-Loopback-Test (Weiterleiten, Trennung). In der App: Raum eröffnet, `scripts/arena-testgast.mjs` beigetreten, Netzkampf in App und Test-Gast identisch (Prüfsumme 3ac85ba2). Nicht geprüft: zwei echte PCs, UDP-Suche über das echte Heimnetz, 2v2 und jeder gegen jeden in der App.
- Unit-Tests (Taktik-Antwort, ungültige Taktik), Node: Replay mit Eingaben gleich, alte Kämpfe ohne Eingaben unverändert. In der App: Qwen3 1.7B steuerte den Kreisel live mit Sprüchen, Replay identisch; Roter Keil mit Tastatur gefahren.

## [1.20.0] – 2026-12-11 – Arena, PC steuern, Nachfragen-Modus

### Neu
- **Nachfragen vor Aktionen:** Einstellung für alle Tools (Einstellungen → Tools im Chat und Knopf „Nachfragen: …“ unter dem Eingabefeld). Manuell = immer fragen, Auto = Harmloses selbst erlauben (Dateien im Arbeitsordner, Code ohne Internet, Bildbearbeitung, Notiz vergessen), Heikles fragen (Kaufen/Senden im Browser, fremde Dateien überschreiben, externe Tools), Immer erlauben = nie fragen. Fragen der KI an dich kommen immer. Was ohne Nachfrage lief, steht in der Tool-Karte („auto“).
- **Datei-Änderungen sichtbar:** Die Tool-Karte zeigt geänderte Dateien mit +/− und Diff (grün/rot), auch zugeklappt. Die Bestätigung zeigt den Diff statt nur die ersten 600 Zeichen.
- **Arena (A1):** Teile-Katalog (`katalog.json`: 4 Rümpfe, 3 Antriebe, Drehbalken, Flipper, Hammer, Kreissäge, Panzerung, Batterie, Aufrichter; Budget 100 Punkte, 60 kg). Vorbereitungsphase: Eine KI baut in höchstens 3 Minuten ihren Bot als JSON (Schema erzwingt erlaubte Teile, der Code prüft Budget und Regeln, bei Fehlern neuer Versuch). Modus „Gleiches Modell“ (Qwen3 1.7B, nur Teile) und „Frei“ (eigene KI, auch Grösse und Form). Sechs einfache Bots als Gegner (Kreisel, Roter Keil, Schieber, Hammer-Hans, Säger, Zielscheibe), so tritt eine KI lokal gegen einfache Bots an. Grube in der Mitte (öffnet nach 60 s), neue Regel „bewegungsunfähig“ (8 s), Aufrichter. Bots werden aus Teilen (teile.glb) zusammengesetzt. Getestet: Unit-Tests für Prüfung und KI-Bauer, Determinismus (auch 6 Bots jeder gegen jeden), in der App: Qwen3 1.7B baute im ersten Versuch in 12 s einen gültigen Bot.
- **Arena (A0):** Neuer Tab mit Roboterkampf in 3D (three.js + Rapier in WebView2). Zwei feste Bots (Kreisel mit Drehbalken, Roter Keil mit Flipper) kämpfen deterministisch: gleicher Seed = gleicher Kampf, Replay prüft das. Zwei Arenen: Stahl-Arena (selbst in Blender gebaut, CC0-Texturen von Poly Haven) und Kolosseum Rom (CC0-Modell von CreativeTrio, Poly Pizza). In der App geprüft; Determinismus in Browser und Node geprüft (`scripts/arena-pruefen.mjs`).
- **Power-Knopf lädt vorab:** Ist kein Modell geladen, lädt ein Klick auf den Power-Knopf die KI des Chats schon vor der ersten Frage (z.B. am Morgen). Ist eins geladen, entlädt er wie bisher. Beim Drüberfahren erscheint ein runder Knopf in der Akzentfarbe, beim Laden ein heller Kreis. In der App geprüft.
- **PC steuern (neues Tool):** Die KI bedient Programme auf dem echten PC: Fenster auflisten und wechseln, Programme starten, Fenster lesen (Windows-Bedienungshilfe, nummerierte Elemente), klicken, tippen, Tastenkürzel, scrollen; KIs mit Bildverständnis auch Bildschirmfoto und Klick auf Pixel. Esc stoppt. Vor dem ersten Eingriff fragt es (je nach „Nachfragen vor Aktionen“). Passwortfelder tippt es nie.
- **Schutzregeln für PC steuern** (Standard an, in den Einstellungen abschaltbar): Rückfrage vor Speichern, vor Ersetzen/Löschen nach Ctrl+A, vor endgültigem Löschen und vor Knöpfen wie Senden, Kaufen, Löschen; vorhandene Dateien nicht ohne Auftrag ändern.
- **Dateien: ersetzen:** Neues Werkzeug ersetzt eine genaue Textstelle, statt die ganze Datei neu zu schreiben.

### Behoben
- **Dateien:** Grössere Dateien wurden beim Schreiben abgeschnitten (Antwort höchstens 4096 Token, jetzt 16'384). Anhängen sichert jetzt auch als .bak.

### Getestet
- Build 0/0, alle Unit-Tests grün (neu: Ersetzen, Diff, Modi). In der App geprüft: Knopf wechselt den Modus, im Modus Auto ändert die KI eine Datei im Arbeitsordner mit ersetzen ohne Nachfrage, die Tool-Karte zeigt den Diff. Nicht geprüft: Browser-Klicks und externe Tools im Modus Auto. PC steuern in der App geprüft: Editor starten, neuen Tab öffnen, tippen, Rückfrage vor Löschen nach Ctrl+A. Beim ersten Test (noch ohne Schutzregeln) hat die KI eine offene Datei mit Ctrl+A überschrieben und gespeichert; sie wurde wiederhergestellt. Im zweiten Test kam statt „2 von KI-Nexus“ nur „ssss…“ an, Ursache noch offen.

## [1.19.1] – 2026-12-03 – Lizenzabfrage für Hunyuan3D

### Geändert
- **Lizenzabfrage:** Vor dem Laden der 3D-Modelle (Hunyuan3D von Tencent) fragt das Setup im Terminal nach. Die Nutzung ist in der EU, in Grossbritannien und in Südkorea nicht erlaubt. Ohne „JA“ wird nichts geladen.

### Behoben
- Im Studio-Modus „3D-Modell erzeugen“ lud „Einrichten“ die Bildbearbeitung statt des 3D-Modells.
## [1.19.0] – 2026-12-03 – Rezepte, Schnellfenster, 3D aus mehreren Ansichten

### Neu
- **3D aus mehreren Ansichten:** Im Studio unter „Weitere Ansichten“ Fotos von links, hinten und rechts dazu, dann rechnet Hunyuan3D-2mv (genauer bei echten Gegenständen). Einrichten: `setup-video.ps1 -Model3DMulti` (ca. 4.9 GB).
- **Agenten-Rezepte:** Tool „Rezepte“ im + (Abläufe aus mehreren Tools). Drei mitgeliefert, eigene unter Einstellungen → Tools → Rezepte.
- **Schnellfenster (Strg+Alt+K):** kurze Frage, kopierten Text übersetzen, kürzen, umformulieren, auf Wunsch mit Bildschirmfoto.
- **Welches Modell wo arbeitet:** neue Übersicht im Create-Hub, mit Befehl zum Einrichten, wenn etwas fehlt.
- **Tipps wegklicken:** Info-Kästen und Erklärtexte haben beim Überfahren ein X. Einstellungen → „Tipps wieder zeigen“.

### Behoben
- Normale Checkboxen hatten dunklen Text auf dunklem Grund (z.B. Zustimmung im Mixer).
- Info-Kasten im Studio schnitt rechts Text ab.
- Bei bearbeiteten Bildern und 3D stand „Vorlage 0.80 · Seed 0“.
## [1.18.0] – 2026-12-03 – 3D aus Bild, externe Tools (MCP), Export

### Neu
- **3D aus Bild:** Studio → Bearbeiten → „3D-Modell erzeugen“ (Hunyuan3D-2mini, `.glb`). Einrichten: `setup-video.ps1 -Model3D`.
- **3D-Vorschau:** Das Modell dreht sich in der Vorschau; mit der Maus ziehen dreht es von Hand.
- **Unterordner in der Galerie:** Bearbeitungen (`bearbeitung\hintergrund`, `…\hochskaliert`, `…\ersetzt`), `3d` und bei Videos `szenen`, auch im Privatordner. Ältere Einträge werden einmal verschoben.
- **Externe Tools (MCP):** MCP-Server (Befehl oder http-Adresse) in Einstellungen → Tools hinzufügen und testen; ihre Werkzeuge nutzt das Tool „Externe Tools“ im Chat, mit Nachfrage vor jedem Aufruf.
- **Export:** Chat als PDF oder als Markdown mit Medienordner (Knopf in der Chat-Liste).
- Trainingsset-Generator merkt sich KI, Anzahl und Stil.

### Behoben
- KN-520 „Get-FileHash wurde nicht erkannt“ beim Einrichten aus der App (geerbter Modulpfad von PowerShell 7).

## [1.17.0] – 2026-12-03 – Wissen, Code, Bildbearbeitung, Protokoll, Texterkennung, Trainingsset

### Neu

- **Protokoll (N4):** Mixer → Protokoll. Aufnehmen (mit Pegel und Pause) oder eine Audio- oder Videodatei wählen. Daraus wird ein Transkript mit Sprechern (faster-whisper, sherpa-onnx) und ein Protokoll mit Überblick, Entscheidungen, Aufgaben und offenen Fragen, geschrieben von der KI aus der Kopfleiste. Sprecher umbenennen, kopieren, Ablage in `data\protokolle`. Auch als Tool „Protokoll“ im Chat (Gedächtnis). Sprecher trennen: `scripts\setup-protokoll.ps1` (ca. 45 MB). Siehe `docs/22-Protokoll.md`.

- **Texterkennung (N5):** neues Tool, liest Text aus Bildern, Belegen und gescannten PDFs, lokal mit der Windows-Texterkennung, ohne Download. Wissen liest jetzt auch gescannte PDFs. Siehe `docs/23-Texterkennung.md`.

- **Trainingsset mit KI erzeugen (N6):** Training → „Mit KI erzeugen …“. Eine KI schreibt Beispiele aus einer Beschreibung oder aus Unterlagen, oder verbessert bestehende. Zuerst kommt alles in eine Vorschau zum Prüfen.

- **Start mit Logo:** Statt eines Konsolenfensters zeigt ein kleines Startfenster die Logo-Animation, während die App vorbereitet wird. Eine neue Installation legt die Verknüpfung „KI-Nexus“ auf dem Desktop an.

- **Studio → Bearbeiten:** Bild zum Bearbeiten und normale Vorschau sind zwei gleich grosse Flächen. Die Maske ist bunt und halb durchsichtig, also auch auf weissen Bildern sichtbar.

### Behoben

- Studio: Absturz beim Öffnen (Pinselgrösse der Maske).

### Geändert

- Zielframework `net10.0-windows10.0.19041.0`, nötig für die Texterkennung. Die App wird beim ersten Start neu gebaut.

- **Wissen (N1):** neues Tool, durchsucht eigene Dokumente in freigegebenen Ordnern (PDF mit Text, Word, Text, Code) und antwortet mit Quellen („Mietvertrag.pdf, S. 2“). Vektor- und Wortsuche mit Reranker, Index in `data\wissen.db`, neue und geänderte Dateien werden vor jeder Suche nachgelesen. Liest nur, ändert nie etwas. Ordner unter Einstellungen → Tools → Wissen, Tool im **+** unter Gedächtnis. Einrichten: `scripts\setup-wissen.ps1` (ca. 1.3 GB, Fehlercode KN-540). Siehe `docs/19-Wissen.md`.

- **Code ausführen (N2):** neues Tool, die KI schreibt Python (numpy, pandas, matplotlib, scipy, sympy) und startet es: genaue Rechnungen, CSV/Excel auswerten, Diagramme als Bild im Chat. Fragt vor jedem Lauf und zeigt den Code, eigener Prozess pro Lauf mit Zeitlimit und 2 GB Speichergrenze, ohne Netz, Ordner pro Chat in `data\code`. Im **+** unter Recherche, Einstellungen unter Tools. Einrichten: `scripts\setup-code.ps1` (ca. 300 MB, Fehlercode KN-550). Siehe `docs/20-Code.md`.

- **Bildbearbeitung (N3):** Hintergrund entfernen (BiRefNet), 2×/4× hochskalieren (Real-ESRGAN) und Stellen ersetzen mit gemalter Maske. Im Studio → Bearbeiten und als Tool „Bild bearbeiten“ im Chat (nimmt das angehängte oder das letzte Bild im Chat). Stellen ersetzen behält die Originalgrösse und ändert nur die Stellen unter der Maske. Einrichten: `scripts\setup-video.ps1 -ImageTools` (ca. 0.5 GB). Siehe `docs/21-Bildbearbeitung.md`. Grundlage von Mael.

### Getestet

- N3: echter Lauf über ComfyUI: Hintergrund 1.2 s (mit Transparenz), 2× 3 s (Transparenz bleibt), Stellen ersetzen 8 s (ausserhalb der Maske Pixel für Pixel gleich). Studio-Oberfläche und Tool im Chat in der App noch nicht geprüft.

- N2: Unit-Tests für das Tool (Nachfragen, Ablehnen, Diagramme, Dateien holen) und den Runner. Echter Lauf: Diagramm, Netzsperre, Endlosschleife nach 5 s gestoppt, 3 GB Speicher abgelehnt. In der App noch nicht geprüft.
- Unit-Tests: 759 grün, 4 übersprungen (echte Läufe nur auf Wunsch). Wissen: Stücke, PDF, Word, HTML, Index nachführen, Suche, Tool im Unter-Chat.
- Echter Lauf mit Qwen3-Embedding und -Reranker (RTX 5070): richtige Datei mit 0.99, Einlesen ca. 40 Stücke pro Sekunde. In der App noch nicht geprüft.

## [1.16.1] – 2026-12-02 – Projekte und Tool-Gruppen

### Neu

- **Projekte in der Chat-Liste:** Chats lassen sich in Projekten gruppieren (anlegen, umbenennen, löschen). Chats per Drag-and-drop in eine Projektgruppe ziehen, mit `+` an der Gruppe einen neuen Chat direkt im Projekt starten. Beim Löschen eines Projekts bleiben die Chats unter „Ohne Projekt“.
- **Tools im +-Menü in drei Gruppen:** Sinne und Medien (Bild, Video, Szenen, Musik, Sprechen), Recherche (Websuche, Browser, Rechner), Gedächtnis (Gedächtnis, Dateien). Nichts wird mehr abgeschnitten.

### Getestet

- Unit-Tests: 732 grün, 2 übersprungen.

## [1.16.0] – 2026-12-01 – Tools im Chat, Mixer mit Stimmen und Musik, KI-Browser

### Neu

- **Tools im Chat (W1):** Die KI kann Tools aufrufen. Jedes Tool arbeitet in einem eigenen Unter-Chat mit eigener Anleitung und mehreren Schritten, in den Chat kommt nur das Ergebnis (spart Kontext). Ein- und ausschalten pro Chat über das **+** unter dem Eingabefeld (wie bei Claude Code) oder mit `/tool <name>`. Nur mit KIs über llama.cpp.
- **Tool-Karte:** Unter jeder Antwort mit Tool eine zugeklappte Karte („Websuche · 3 Schritte · 1'820 Token im Unter-Chat · 12 s“), aufgeklappt mit Auftrag, Schritten und Ergebnis. Bleibt nach einem Neustart erhalten.
- **Websuche:** sucht über DuckDuckGo (ohne Konto, nur die Suchbegriffe gehen raus), auch mehrere Fragen auf einmal, liest die besten Seiten und antwortet mit Quellen. Adressen im eigenen Netz (localhost, 192.168.…) sind gesperrt. SearXNG kommt später.
- **Dateien:** liest, listet und schreibt Textdateien (txt, md, html, cs, py …) im Arbeitsordner `data\arbeitsordner` und in Ordnern, die man unter Einstellungen → Tools freigibt. Schreiben fragt jedes Mal nach und sichert die alte Fassung als `.bak`.
- **Bild:** Beschreib ein Bild im Chat, die KI schreibt den Prompt (mit Negativ-Prompt), wählt Modell, Format und Seed, entlädt sich, das Studio rechnet im Hintergrund, und das Bild erscheint im Chat (nicht in der Galerie). Änderungswünsche wie „heller“ oder „ohne Hut“ passen das letzte Bild an, ein angehängtes Bild kann abgewandelt werden. Braucht NVIDIA und ein eingerichtetes Bildmodell.
- **KI-Browser:** neues Tool. Die KI öffnet ein eigenes, sichtbares Browserfenster und erledigt dort Aufgaben (recherchieren, Formulare, einfache Spiele, reservieren). Passwörter, Karten- und Kontodaten tippt sie nie, vor Buchen, Kaufen und Senden fragt sie, Bezahlen und Anmelden übergibt sie dir. Knopf „KI stoppen“ im Fenster. Mit Bild-KIs kann sie die Seite auch ansehen. Siehe `docs/18-Browser.md`.
- **Hugging Face für den Mixer:** im Create-Hub neue Filter „Stimmen (Piper)“ und „Musik und LoRAs (ACE-Step)“. Stimmen landen in `models\voice\piper`, Musikmodelle und LoRAs in `models\music`. Im Mixer → Musik wählst du Modell und LoRA (mit Stärke).
- **Mixer-Tab** (`Strg + 7`, Kopfhörer um ein Mikrofon) mit **Stimmen | Musik**.
- **Musik:** Lieder mit Gesang (auch Deutsch) oder instrumental mit ACE-Step 1.5 Turbo (Apache 2.0) über das ComfyUI des Studios. Die Kopf-KI schreibt auf Wunsch Titel, Stil, Tempo, Tonart und Liedtext. Länge 30 s bis 4 min, Bibliothek in `data\musik` mit „Übernehmen“. Gemessen: 45 s Lied in 14 s. Einrichten: `scripts\setup-video.ps1 -Music` (ca. 10 GB).
- **Musik im Chat:** neues Tool, die KI komponiert ein Lied und legt es in den Chat (Änderungswünsche passen das letzte Lied an).
- **Stimmen** (im Mixer): Text sprechen lassen (Piper oder Chatterbox), **eigene Stimmen anlegen** aus 10–20 Sekunden Aufnahme (Mikrofon oder Datei, nur mit Zustimmung), Hörprobe, Stimme einer KI geben. Chatterbox Multilingual v3 (Resemble AI, MIT) mit Wasserzeichen. Einrichten: `scripts\setup-stimmen.ps1` (ca. 6 GB, Fehlercode KN-530).
- **Sprechen:** neues Tool im Chat, liest einen Text mit der Stimme der KI (auch einer eigenen) vor, die Aufnahme kommt in den Chat.
- Eigene Stimmen sprechen auch im Gespräch und im Fun-Tab (privat). Die Feineinstellungen der KI bieten sie an.
- **Video:** Beschreib ein Video im Chat, die KI schreibt den Prompt für LTX-2.3, wählt Länge, Format und Startbild (angehängtes Bild, letztes Bild im Chat oder „mach weiter“ vom letzten Video). Das Video erscheint mit Vorschau und ▶ im Chat, nicht in der Galerie.
- **Szenen:** längere Videos aus 2 bis 6 Szenen, die nahtlos ineinander übergehen (jede startet mit dem letzten Bild der vorherigen), zusammengesetzt und im Chat.
- **Rechner:** rechnet Formeln, Prozent, Zinsen und Datumsfragen genau statt im Kopf der KI.
- **Gedächtnis:** Die KI merkt sich Dinge über alle Chats hinweg in `data\gedaechtnis.md` (lesbar und von Hand änderbar). Vergessen fragt nach.
- **Seitenleiste im Chat** (Knopf „Umgebung & Kontext“ oben rechts, ein- und ausblendbar): festgelegte Umgebung (KI, Modell, Kontext, Thinking, Systemprompt, Tools, Ordner), Kontext-Balken (Systemprompt, Zusammenfassung, Tools, Verlauf, Bilder, Platz für die Antwort, frei).
- **Komprimieren:** Die aktuelle KI fasst ältere Nachrichten zusammen, die letzten zwei Fragen mit Antwort bleiben wörtlich. Im Chat bleibt alles sichtbar, ans Modell geht nur noch die Zusammenfassung. Knopf in der Seitenleiste oder `/komprimieren`, „Verwerfen“ macht es rückgängig.
- **Terminal:** neue Befehle `/tools`, `/tool <name>`, `/kontext`, `/komprimieren`. Tool-Läufe und Bilder stehen auch im Terminal-Stil.
- `chats.db` Version 2 (Tools pro Chat, Tool-Läufe) und Version 3 (Zusammenfassung). Alte Chats werden beim Start automatisch übernommen.

### Behoben

- Alte Chats waren nach dem Update nicht sichtbar (Datenbank-Version 2 ohne die Spalten fürs Komprimieren). Die Zusammenfassung hat jetzt eine eigene Version 3, bestehende Chats bleiben erhalten.
- KI-Browser: hörte nach ein, zwei Schritten auf (eine gelesene Seite füllte den Unter-Chat). Seiten sind jetzt kürzer (sichtbare Elemente zuerst), ältere Seiten werden im Unter-Chat zu einer Zeile, bis zu 40 Schritte.
- KI-Browser: Nach dem Entladen oder Komprimieren weiss die KI, welche Seite im Fenster offen ist, und macht dort weiter (das Tool liest die Seite zu Beginn selbst). Die KI bot sonst an, man solle es selbst machen.
- Tools bekamen ab der zweiten Runde einer Antwort die früheren Läufe nicht mehr mit.

### Getestet

- Unit-Tests: 733 grün (Tool-Schleife, Unter-Chat, Dateien, Websuche, Kontext, Komprimieren, Video, Szenen, Rechner, Gedächtnis, Stimmen, Musik, Browser-Regeln, Hugging Face).
- Machbarkeit auf RTX 5070 (8 GB): Chatterbox v3 etwa Echtzeit, 3.8 GB VRAM; ACE-Step 1.5: 45 s Lied in 14 s.
- In der App von Mael abgenommen: Tools im Chat, Seitenleiste, Komprimieren, Mixer. Noch nicht in der App geprüft: KI-Browser nach dieser Überarbeitung, Downloads von Stimmen und Musik-LoRAs.

## [1.15.0] – 2026-12-01 – Einfachere Installation, jeder Laptop, mehr Modelle

### Neu

- **Installation einfacher:** Selbst installieren muss man nur noch das .NET 10 SDK (ein neueres geht auch). llama.cpp und uv lädt das neue `scripts\einrichten.ps1` ohne Rückfrage, nach der Installation und bei jedem Start (`Start-KI-Nexus.bat`). Fehlt uv, holen es auch die Skripte für Sprache, Training und Video selbst.
- **Fehlercodes:** Geht bei Installation, Start oder Einrichten etwas schief, zeigt eine Windows-Meldung „Fehlercode KN-xxx ist fehlgeschlagen“ mit Knopf zur Hilfe-Seite `docs/13-Fehlercodes.md` (Ursache und Lösung pro Code). Alles steht auch in `data\logs\installation.log`, Build-Fehler in `data\logs\build.log`. Exit-Code = Nummer des Codes.
- **Für KI-Assistenten:** `docs/14-LLM-Installation.md`, eine Kurzanleitung für LLMs, die KI-Nexus für jemanden installieren (mit `-NoPopup`, ohne Meldungsfenster).
- **Dein Laptop (K0):** KI-Nexus erkennt Grafikkarten aller Hersteller (NVIDIA, AMD, Intel, auch integrierte), Treiber, CUDA-Version, Prozessor (AVX2/AVX-512) und RAM. Die Kopfleiste zeigt die Grafikkarte (z.B. „NVIDIA · RTX 5070 · 8 GB“), der Tooltip alles. VRAM-Anzeige jetzt auch für AMD und Intel. Neuer Bereich Einstellungen → **Dein Laptop**: was geht (Chat, Bild, Video, Training) und warum nicht, Knopf „Angaben kopieren“.
- **Passender llama.cpp-Build (K1):** `setup-engines.ps1` wählt CUDA 13.4, CUDA 12.4, Vulkan (AMD, Intel) oder CPU selbst, auch für Windows auf ARM. `version.json` kennt jetzt Build-Art und alle Modell-Architekturen der Version. Studio und Training sagen auf Laptops ohne NVIDIA klar, warum sie nicht gehen. Neuer Fehlercode KN-303, KN-310 gilt jetzt nur ohne brauchbare Grafikkarte.
- **Ampel mit Gründen (K2):** Statt nur „zu gross“ sagt die Ampel, warum etwas nicht passt, mit Lösung: unbekannte Architektur, kein Chat-Modell, gesperrt, Projektor fehlt, nicht umwandelbar, falscher Build, zu gross (mit der kleineren Variante oder dem Kontext, der passt). Stürzt llama-server beim Laden ab, steht die Ursache in klaren Worten da (Speicher, Architektur, Datei kaputt, Treiber). Die Feineinstellungen nennen bei zu wenig Speicher den Kontext, der passt.
- **Mehr Modelle (K3):** Filter in der Hugging-Face-Suche (GGUF, Chat in allen Formaten, Versteht Bilder, Bild, Video). Modelle ohne GGUF (nur safetensors) lädt KI-Nexus und wandelt sie selbst um (Q4_K_M, Q5_K_M, Q8_0; mit Bild-Projektor, wenn möglich). Braucht die Python-Umgebung vom Training, die App bietet sie an. 321 Architekturen sind umwandelbar.
- **Zusatzdateien automatisch (K4):** Bild- und Videomodelle laden fehlende Text-Encoder und VAEs gleich mit (mit Prüfsumme, vorhandene werden übersprungen).
- **Studio: Szenen.** Längere Videos aus mehreren Clips: Projekt, Stil-Text, Szenen als Liste (eine pro Zeile, wahlweise mit Sekunden). Ab Szene 2 startet jede mit dem letzten Bild der vorherigen. Die Szenen laufen über die Warteschlange, fertige bleiben (Fortsetzen nach Neustart), „Ab Szene N neu erzeugen“. Zusammensetzen mit PyAV (`python/video/szenen_zusammen.py`), das Video kommt in die Galerie.
- **Szenen-Zeilen:** Jede Szene hat eine eigene Zeile mit Länge und Beschreibung (`+`/`−`, von Mael). Mehrzeilige Beschreibungen bleiben eine Szene. Nach dem fertigen Film werden die einzelnen Clips gelöscht, damit ein neuer Durchgang wirklich neu erzeugt. Die Längen-Auswahl unten ist im Szenen-Modus ausgeblendet.
- **Bild-Album:** Varianten aus einem Auftrag stehen als eine Kachel in der Galerie, im grossen Bild blättert man mit ◀ ▶, „Nur dieses behalten“ legt die anderen in den Papierkorb.
- **Feste Antwortform:** Eine Anfrage kann ein JSON-Schema mitgeben (`ChatRequest.ResponseSchema`). llama.cpp bekommt es als `json_schema`, Ollama als `format`, das Modell muss dann genau diese Form schreiben.
- **Markierungen** der Form `[[wort:…]]` (z.B. `[[gefuehl:freude]]`) werden im Chat nie angezeigt (`EmotionTags.Strip`).
- **Optionale Module:** Der Stil „Gespräch“ ist aus dem Chat-Tab und den Einstellungen verschwunden. Neu gibt es eine Andockstelle für optionale Module (`Modules/AppModules.cs`), die nur geladen werden, wenn sie neben der App liegen.
- `global.json` nimmt jedes .NET SDK ab 10.0.100 (vorher nur 10.0.400 und neuere 10er).

### Behoben

- Umwandeln von safetensors: Python fand die Umwandlungs-Skripte nicht (`ModuleNotFoundError: conversion`), gefunden in der Abnahme.

### Getestet

- Installation aus ZIP in einen leeren Ordner (llama.cpp mit Prüfsumme geladen, 77 s), danach `Start-KI-Nexus.bat` gebaut (SDK 11.0.100, ohne Warnungen) und gestartet. Fehlerfälle KN-100 (kein dotnet), KN-101 (nur SDK 9), KN-202 (kaputte ZIP) liefern den richtigen Exit-Code, die Windows-Meldung erscheint.
- Abnahme in der App durch Mael (Kopfleiste, Dein Laptop, Hugging Face, Umwandeln). Umwandeln ohne App geprüft: Qwen3-0.6B → Q4_K_M in 15 s (0.48 GB). Alte Repositories wie `openai-community/gpt2` lassen sich nicht umwandeln (llama.cpp), dafür gibt es eine klare Meldung.
- Abnahme: 3 Szenen mit dem offiziellen Modell ohne sichtbaren Sprung, 8 min 28 s. 498 Unit-Tests. Details in `docs/10-Video.md`.
- 571 Unit-Tests, Build ohne Warnungen.

## [1.14.0] – 2026-11-05 – Privatordner, eigene Vorlagen, eigene Grundmodelle

### Neu

- **Studio: Privatordner.** „In den Privatordner“ beim gewählten Video oder Bild, Schalter „Im Privatordner speichern“ für neue Aufträge. Private Einträge stehen nur unter dem Galerie-Filter „Privat“ (`data/videos/privat`, `data/images/privat`). Versteckt, nicht verschlüsselt.
- **System-Prompt: eigene Vorlagen.** Den Prompt im Editor unter einem Namen speichern, danach wie die eingebauten einfügen (auch im Assistenten „Neue KI“), mit ✕ löschen. Datei `data/prompt-vorlagen.json`.
- **Training: eigene Grundmodelle.** „Prüfen und hinzufügen“ für jedes Originalmodell von Hugging Face bis 5B Parameter mit passender Bauart und Chat-Vorlage. „Vorschläge aus meinen Modellen“ sucht zu heruntergeladenen GGUF-Modellen das Original. Datei `data/training/eigene-modelle.json`.

### Behoben

- Studio: Fertige Bilder oder Videos erschienen doppelt in der Galerie, wenn ein anderer Filter aktiv war.

### Getestet

- Abnahme in der App: Privatordner hin und zurück, eigene Vorlage speichern und löschen, Training mit dem eigenen Modell SmolLM2-360M (llama) in 46 s inkl. Download und Umwandlung. 493 Unit-Tests.

## [1.13.0] – 2026-11-03 – Installieren und Updates

### Neu

- **Installieren mit einem Befehl:** `irm https://raw.githubusercontent.com/MaelVW/KI-Nexus/main/scripts/install.ps1 | iex` lädt die neueste freigegebene Version, baut sie und startet sie (`scripts/install.ps1`).
- **Updates in der App:** Einstellungen → Updates → „Nach Updates suchen“ (nur auf Klick, nie beim Start, eine einzige Anfrage an GitHub). „Jetzt aktualisieren“ schliesst die App, ersetzt die Programmteile und startet neu. Chats, Einstellungen, Modelle, Engines, Python-Umgebungen und KIs bleiben.
- **Releases:** `scripts/release.ps1` gibt eine Version als GitHub Release frei (Tag und Text aus dem Changelog). Updates gibt es nur für freigegebene Versionen.
- Ein Entwickler-Ordner (git) wird nie vom Update überschrieben.
- `install.ps1` ist nur ASCII und ohne BOM, damit es mit `irm | iex` und mit `powershell -File` läuft.
- Doku: `docs/12-Updates.md`. 478 Unit-Tests.

## [1.12.0] – 2026-11-03 – Training 2, T1: Weitertrainieren mit Versionen

### Neu

- **Weitertrainieren (Training 2, T1):** Ein früherer Adapter lernt mit neuen Beispielen oder mehr Durchgängen weiter (`train.py` mit `resumeAdapterDir`, PEFT lädt den Adapter trainierbar).
- **Versionen:** Jede Runde hat einen eigenen Ordner (`runs/<name>/v<n>`) und einen eigenen Adapter (`<name>-v<n>.gguf`), mit `version.json`. Ältere Trainings gelten als v1. „Für diese KI verwenden“ wechselt die Version, auch zurück.
- Wahl „Neu beginnen / Weitertrainieren“, vorsichtigeres Lerntempo beim Weitertrainieren, Loss-Kurve über alle Runden, Warnung bei Loss unter 0.05 (auswendig gelernt).

### Geändert

- Ein neues Training löscht keinen alten Arbeitsordner mehr. Ein schon vergebener Name geht nur noch mit „Weitertrainieren“.

### Getestet

- Abnahme: Test-KI v1 (12 Beispiele), v2 mit 10 neuen Beispielen weitertrainiert (Loss startet bei 1.48 statt 6.12). v2 kennt Name und Lieblingsfarbe, Wechsel auf v2 und zurück auf v1 in der App.
- 464 Unit-Tests.

## [1.11.0] – 2026-11-03 – Bild: eigene Bildmodelle, Vorlage (Bild zu Bild)

### Neu

- **Eigene Bildmodelle im Studio:** FLUX.2 klein (4B und 9B) und Z-Image, die man selbst lädt (Hugging Face oder Import), erscheinen in der Auswahl. Erkannt am GGUF-Kopf und an der Grösse einzelner Tensoren (`ImageModelCatalog`, `GgufReader.ReadTensorShapes`). Nicht nutzbare Modelle (FLUX.1, FLUX.2 dev, Lumina) zeigen den Grund.
- Create-Hub: „Im Studio nutzen“ für Bild- und Videomodelle. Hugging Face: Etikett „Bildmodell (FLUX / Z-Image)“ und eigene Rückfrage.
- **Vorlage (Bild zu Bild):** Ein Bild ist der Ausgangspunkt, mit Schieber für die Stärke (0.2–1.0, Standard 0.8). Geht mit FLUX.2 klein und Z-Image. Im Studio „Vorlage (optional)“ und an jedem Bild der Galerie „Als Vorlage für ein Bild“.
- Geprüft: Z-Image Turbo kann keine echten Referenzbilder (Artefakte), Bild zu Bild aber schon (`docs/11-Bild.md`).
- Abnahme in der App: Modellauswahl mit beiden Modellen, Hütte als Vorlage (Herbst) in 18 s für 2 Bilder.
- 457 Unit-Tests, echter Lauf mit Referenz und Vorlage bestanden.

## [1.10.0] – 2026-11-03 – Bild: Referenzbilder

### Neu

- **Referenzbilder bei Bildern:** bis zu 3 Bilder, an denen sich FLUX.2 klein orientiert (dieselbe Person, dasselbe Tier, derselbe Ort). Im Prompt sagt man, was damit passieren soll. Jede Referenz kostet ca. 5 s.
- Im Studio: Bereich „Referenzbilder (optional)“ und an jedem Bild der Galerie „Als Referenz für ein Bild“.
- Die Galerie behält Kopien der Referenzen, „Prompt übernehmen“ und „Nochmal“ nehmen sie mit.
- Z-Image Turbo kann keine Referenzen. Der Hinweis im Studio sagt das.
- Abnahme in der App: Hütte als Referenz, „dieselbe Hütte im Sommer“ in 21 s. Echter Lauf mit Referenz über die Schnittstelle bestanden. 440 Unit-Tests.

## [1.9.0] – 2026-11-03 – Bild B0–B2: Bildgenerierung im Studio

### Neu

- **Bildgenerierung** über dasselbe ComfyUI wie die Videos. Standard: **FLUX.2 klein 4B** (Apache 2.0, 4 Schritte), ein Bild in 1024×1024 in ca. 10 s. **Z-Image Turbo** geht auch, wenn die Datei da ist (besser bei Schrift, ca. 25 s).
- B0: beide Modelle gemessen (Zeit, VRAM, RAM, Qualität), Ergebnis und Empfehlung in `docs/11-Bild.md`, Testskript `python/image/b0_test.py`.
- B1: `ImageRequest` (Format, 1–4 Bilder, Seed), `ImageModelSet`, zwei Workflow-Vorlagen, `GenerateImageAsync` mit Fortschritt und Abbrechen. Alle Bilder eines Auftrags in einem Durchgang.
- `scripts\setup-video.ps1 -Images` lädt Bildmodell, Text-Encoder (Qwen3 4B) und VAE nach `models\image` (ca. 12 GB, mit Prüfsumme).
- B2: Der Tab **Video** heisst jetzt **Studio**, mit Umschalter **Video | Bild**. Eigener Prompt pro Art, „Prompt verbessern“ auch für Bilder.
- Gemeinsame **Warteschlange** für Videos und Bilder.
- **Galerie mit Filter** Alle / Videos / Bilder. Bilder liegen in `data/images`. Ein gewähltes Bild steht gross statt des Players.
- **„Als Startbild für ein Video“:** aus einem Bild sofort einen Clip machen.
- Abnahme in der App: 4 Bilder in 34 s (inkl. Start von ComfyUI), daraus ein Video in 2 min 11 s, Galerie-Filter geprüft.
- 437 Unit-Tests (vorher 418), dazu ein echter Bild-Lauf über die Schnittstelle (`KINEXUS_VIDEO_TEST=1`).

### Geändert

- Der Ablauf im Backend (Start, Sperre, Meldungen von ComfyUI) ist für Video und Bild derselbe. Video verhält sich wie vorher.

### Doku

- **Bauplan Bild, Training 2 und Szenen** (`docs/Bauplan-Bild-und-Szenen.md`): Bildgenerierung (B0–B2), Weitertrainieren und Trainingsdaten mit einer KI (T1–T2), längere Videos aus Szenen mit Keyframes und Warteschlange (S0–S3). Noch nichts gebaut.

## [1.8.0] – 2026-11-02 – Video V4: Bild zu Video, Prompt verbessern, Warteschlange

### Neu

- **Bild zu Video:** Startbild wählen. Das Video beginnt mit diesem Bild (`LTXVImgToVideoInplace`, zugeschnitten auf das Format). Die Galerie behält eine Kopie des Startbilds.
- **Prompt verbessern:** Die KI aus der Kopfleiste macht aus einer Idee, auch auf Deutsch, einen englischen Video-Prompt. Mit „Rückgängig“. Danach wird das Chat-Modell wieder entladen, wenn es erst dafür geladen wurde.
- **Warteschlange:** „In die Warteschlange“ legt Aufträge mit allen Einstellungen ab, sie laufen nacheinander. Das Formular bleibt bedienbar, während ein Video entsteht.
- Der Dateidialog für Bilder hat einen eigenen Titel pro Zweck.
- Abnahme in der App: Prompt verbessert (Qwen, 15 s), Bild zu Video in 1 min 34 s, zwei Videos über die Warteschlange.
- 418 Unit-Tests (vorher 411).

## [1.7.0] – 2026-11-02 – Video V3.1: dev-Modelle

### Neu

- **dev-Modelle von LTX-2.3** im Video-Tab: 20 Schritte mit CFG 4 und Negativ-Prompt (`LTXVScheduler`). Vorher galten sie als nicht nutzbar, und Modelle ohne Art im Namen wurden mit distilled verrauscht.
- **Ablauf wählbar** („Schnell: distilled“ / „Genau: dev“), Vorgabe aus dem Dateinamen, gemerkt pro Modell (`video.devByModel`).
- Feld **Negativ-Prompt** beim dev-Ablauf, leer = Standard von Lightricks.
- Text-Encoder und VAEs gelten für dev und distilled (Gewichte verglichen: gleich).
- Das offizielle Modell steht in der Auswahl immer zuoberst.
- Test: dev Q2_K, 512×320, 2 s in 4 min 08 s, scharfes Bild. 411 Unit-Tests.

## [1.6.0] – 2026-11-02 – Video V3: Videomodelle im Create-Hub

### Neu

- **Modellwahl im Video-Tab:** das offizielle LTX-2.3 und alle passenden Videomodelle aus `models/` (z.B. von Hugging Face). Die App merkt sich die Wahl (`video.modelPath`).
- **Create-Hub:** Videomodelle zeigen „Nutzbar im Video-Tab“ und den Knopf „Im Video-Tab nutzen“ statt „Neue KI daraus“ und „Ladetest“. Für Videomodelle gibt es keine Ampel.
- **Hugging-Face-Suche:** Etikett „Videomodell (LTX)“, eigene Rückfrage vor dem Download, nach dem Download „Im Video-Tab nutzen“. Gleiche Stufen mehrmals im Repository haben jetzt den Ordner im Namen, z.B. „Q2_K (distilled-1.1)“.
- **ComfyUI** bekommt Modelle aus anderen Ordnern über `kinexus-paths.yaml`, ohne Kopie. Bei einem neuen Ordner startet es kurz neu.
- `setup-video.ps1 -Companions`: nur Text-Encoder, Projektion und VAEs. Der Video-Tab startet das Skript auf Knopfdruck in einem eigenen Fenster.
- Abnahme: `unsloth/LTX-2.3-GGUF` Q2_K (distilled-1.1) in der App gesucht, geladen und im Video-Tab genutzt (Clip in 2 min 06 s). „In den Papierkorb“ geprüft.
- 410 Unit-Tests (vorher 397).

### Behoben

- LTX-2.3-Dateien ohne `model_version` (z.B. von Unsloth) galten als „Version unbekannt“. Jetzt erkennt die App die Version am eingebetteten `config`.
- Beim Schliessen der App lief das Aufräumen des Video-Tabs zweimal und brach mit einer Ausnahme ab (seit 1.5.0).
- Kurz „Bilder erzeugen …“ am Anfang eines Videos.

## [1.5.0] – 2026-11-02 – Video (Bauplan Video, V0 bis V2)

### Neu

- **Video-Tab** (`Strg + 6`, V2):
  - Auftrag mit Prompt, Format (quer, hochkant, klein), Länge (2–10 s), Ton und Seed.
  - Speicher-Ampel: freier RAM, Grösse, Chat-Modell geladen, Akku.
  - Fortschritt mit Abschnitt, Schritten, Rest- und Wartezeit. Abbrechen.
  - Player und Galerie mit Vorschaubildern: Prompt übernehmen, nochmal mit gleichem oder neuem Seed, Ordner öffnen, in den Papierkorb.
- Fertige Videos liegen in `data/videos` (MP4, PNG, JSON mit allem zum Nachbauen).
- **Während ein Video entsteht, ist der Chat gesperrt** (`EngineManager.Block`). Der Chat sagt klar, warum. Ein geladenes Chat-Modell wird nach Rückfrage entladen.
- ComfyUI endet nach 10 Minuten ohne Video (`video.idleStopMinutes`) und beim Schliessen der App. Knopf „ComfyUI beenden“.
- Die Workflow-Vorlage speichert ein Vorschaubild (das mittlere Bild des Videos).
- Abnahme in der App: Clip 768×512, 4 s, mit Ton in 2 min 59 s. Zweiter Clip abgebrochen, ersten abgespielt, danach normal gechattet.
- 397 Unit-Tests (vorher 385).
- **Bauplan Video** (`docs/Bauplan-Video.md`): Erweiterung für Videomodelle wie LTX-2.3, mit Phasen V0 bis V4.
- **Video V0 – Machbarkeitstest (ohne App):** ComfyUI v0.43.0 mit ComfyUI-GGUF in `engines/comfyui`, Umgebung über `python/video/pyproject.toml`, Workflow `python/video/workflows/ltx23-text-zu-video.json`, Testskript `python/video/v0_test.py`.
- Ergebnis: LTX-2.3 (22B, distilled, Q4_K_M) erzeugt auf der RTX 5070 Laptop (8 GB) einen Clip mit 768×512 Pixeln und 3.9 s, mit Ton, in ca. 2½ Minuten. Der RAM ist der Engpass. Mit `--cache-none` lagert Windows nur noch 3 GB aus statt 9 GB. Messwerte in `docs/10-Video.md`.
- **Video V1 – Engine (noch ohne Oberfläche):**
  - `IVideoBackend` mit `VideoRequest` (prüft die LTX-Regeln), `VideoModelSet` und Fortschritts-Meldungen (Core).
  - `ComfyVideoBackend` (Engines): startet ComfyUI unsichtbar auf 127.0.0.1 (`--offline`, `--cache-none`), schickt den Workflow, meldet Abschnitte und Schritte über den WebSocket, bricht mit `/interrupt` ab, gibt mit `/free` Speicher frei.
  - Die Workflow-Vorlage ist in die DLL eingebettet. Bei CFG 1 setzt sie `ConditioningZeroOut` statt eines Negativ-Prompts ein (ca. 4 s schneller).
  - `scripts/setup-video.ps1` richtet alles ein. Mit `-Models` lädt es die 24 GB Modelle mit Prüfsumme.
  - Neue Einstellung `ports.comfyUi` (Standard 8188).
  - 385 Unit-Tests (vorher 356) und ein echter Testlauf über die Schnittstelle (`KINEXUS_VIDEO_TEST=1`): Video in 97 s, Abbrechen sofort.

## [1.4.0] – 2026-11-01 – Meilenstein 8: Training

### Neu

- **Training-Tab** in vier Schritten: Datensatz, Grundmodell, Training, Ergebnis. Oben stehen die ehrlichen Grenzen (LoRA, bis ca. 4B Parameter).
- **Datensatz:** Beispiele von Hand, aus Chats (alle Antworten mit Daumen hoch) oder als JSONL importieren (mehrere übliche Formate). Gespeichert in `data/training/datensatz.jsonl`.
- **Grundmodelle:** Qwen3 1.7B (empfohlen), 0.6B und 4B (mit 4 Bit), mit VRAM-Schätzung. Das Originalmodell lädt die App beim ersten Training von Hugging Face.
- **Training** mit PEFT (LoRA) im Python-Worker `python/training/train.py`: Fortschritt, Loss-Kurve, Restzeit, VRAM, Abbrechen. Ein geladenes Modell wird vorher entladen.
- **Ergebnis:** Grundmodell (Q8_0) und Adapter werden nach GGUF umgewandelt (Skripte von llama.cpp in derselben Version). „Als neue KI speichern“ legt eine KI mit `--lora` an.
- `scripts/setup-training.ps1`: eigene Umgebung `python/training/.venv` mit PyTorch 2.14 + CUDA 13.0, transformers, PEFT, bitsandbytes.
- Abnahme: Qwen3-1.7B mit 24 Beispielen in ca. 1 Minute trainiert (Loss 4.71 → 0.51), danach als KI „Nexi“ im Chat genutzt.
- 356 Unit-Tests (vorher 330).

### Hinweis

- Abbrechen geht über eine Datei `stop` im Arbeitsordner, nicht über stdin: Unter Windows blockiert ein Thread, der auf stdin wartet, schon `import torch`.

## [1.3.0] – 2026-10-31 – Meilenstein 7: Gespräch-Feinschliff

### Neu

- **Standard-Modus pro KI:** Feineinstellungen → Gespräch → „Gespräch startet mit“ (Push-to-Talk oder Freihändig).
- **Modus pro Chat:** Der Schalter im Gesprächsfenster gilt für den Chat und wird gespeichert (`chats.voice_mode`).
- **Freihändig startet von selbst**, sobald der Gespräch-Stil sichtbar wird (abschaltbar).
- **Unterbrechen durch Sprechen** (Freihändig): Sprichst du dazwischen, hört die KI sofort auf, und deine neue Frage wird aufgenommen. Mit Echo-Prüfung für Lautsprecher (abschaltbar).
- **Weibliche Stimme:** Ramona (jung) als neue Standardstimme, dazu Kerstin und zwei ausgesuchte Sprecherinnen aus `de_DE-mls-medium`. Hörproben in `models\voice\samples\`.
- **Sprechtempo** (Schneller, Normal, Ruhig, Langsam) in den Einstellungen und pro KI. Stimme und Tempo wechseln ohne Neustart der Sprache.
- Draft-Messung am Netzteil: 47–48 statt 37–41 Token/s, 0.5 GB mehr VRAM (docs/02-Engines.md).

- **Warnung bei Bild- und Video-Modellen:** GGUF gibt es auch für Modelle, mit denen man nicht chatten kann (z.B. LTX-Video oder FLUX für ComfyUI). Die Hugging-Face-Suche erkennt sie an Architektur, Art und Schlagwörtern („kein Chat-Modell“) und fragt vor dem Download nach. Der Import lehnt sie ab. In der Übersicht steht eine rote Zeile, der Assistent „Neue KI“ zeigt sie nicht, und über dem Chat erscheint ein Hinweis.

## [1.2.0] – 2026-10-31 – Meilenstein 6: System-Prompt und Feineinstellungen

### Neu

- **System-Prompt-Tab:** KI-Liste, Editor mit Token-Schätzung, Vorlagen zum Einfügen an der Cursor-Stelle, Speichern und Verwerfen.
- **Versionen:** Die App merkt sich die letzten 10 Fassungen pro KI (`system_prompt_versions` in `data/chats.db`), beim ersten Speichern auch den bisherigen Prompt. Die Liste zeigt, was sich geändert hat. Eine alte Fassung holt man mit einem Klick in den Editor.
- **Kurzer Test** im Tab: Test-Chat mit dem Prompt aus dem Editor, auch ungespeichert. Thinking aus, nichts wird gespeichert, mit Stopp.
- **Eigenes Ollama-Modell pro KI:** Beim Speichern einer Ollama-KI erstellt die App über `POST /api/create` ein Modell mit dem Namen der KI (z.B. `mael-ki-ollama` = `gemma4:26b` + Prompt + Werte). Das Grundmodell bleibt unverändert. Knopf „Ollama-Modell aktualisieren“, falls Ollama beim Speichern nicht lief.
- **Feineinstellungen-Tab:** Temperatur, top_p, top_k, min_p, Wiederholungs- und Themen-Strafe, Kontextlänge, Antwortlänge, Thinking, GPU-Layer, MoE-Experten auf CPU, Geladen halten. Jede Einstellung mit Erklärung und Tooltip, jede Eingabe wird geprüft.
- **Speicher-Schätzung mit Warnung:** Ampel und Schätzung zur gewählten Kontextlänge. Warnung, wenn der Speicher knapp wird oder nicht reicht.
- **Auf Standard zurücksetzen:** Empfehlungen des Herstellers aus der GGUF-Datei (`general.sampling.*`), ergänzt mit den Ollama-Parametern.
- **Draft-Modell als Schalter** (Standard aus), nur wenn das Modell einen Draft hat. llama-server bekommt dann `-md … --spec-type draft-mtp`.
- Warnung beim KI-Wechsel mit ungespeicherten Änderungen.
- 313 Unit-Tests (vorher 280).

### Geändert

- Der GGUF-Leser liest auch `min_p`, `penalty_repeat` und die Anzahl Schichten.
- Ändert man Draft, Kontext oder GPU-Werte einer geladenen KI, lädt die App sie bei der nächsten Frage neu. Ein neuer Systemprompt braucht kein Neuladen.

## [1.1.0] – 2026-10-31 – Meilenstein 5: Alternate Launch

### Neu

- **Alternate Launch:** Knopf (Weltkugel) in der Kopfleiste mit Statuspunkt. Das Panel hat Starten, Im Browser öffnen, Stoppen, einen Hinweis und das Log.
- Startet Open WebUI wie bisher von Hand (`uvx --python 3.11 open-webui@<Version> serve`), aber nur auf 127.0.0.1, mit `DATA_DIR` und ohne Telemetrie. Wartet, bis Open WebUI antwortet, und öffnet dann den Browser.
- Prüfung vor dem Start: Ist uvx da? Ist der Port frei (oder läuft Open WebUI schon)? Läuft Ollama oder llama-server? Mit Anleitung, wie Open WebUI llama-server einbindet.
- Nimmt den bestehenden Geheimschlüssel von Open WebUI, damit Anmeldungen gültig bleiben.
- „Beim Schliessen von KI-Nexus beenden“ (Standard ein). Aus: Open WebUI läuft weiter, und KI-Nexus findet es beim nächsten Start wieder und kann es stoppen.
- Log in `data/logs/open-webui.log`.
- 280 Unit-Tests (vorher 257).

### Geändert

- `JobObject` ist öffentlich und kann alle Prozesse darin beenden oder auflisten. `ProcessSupervisor.Start` kann Programme ausserhalb des gemeinsamen Job Objects starten.
- Fehler beim Aufräumen der Dienste halten das Beenden der App nicht mehr auf.

## [1.0.0] – 2026-10-31 – Meilenstein 4: Gespräch-Stil

Version 1.0 = Meilensteine M0 bis M4: Chat in drei Stilen und der Create-Hub.

### Neu

- **Gespräch-Stil** im Chat-Tab: Orb in der Mitte (pulsiert beim Zuhören, Ring dreht sich beim Verstehen und Denken, wächst mit der Stimme), Mitschrift darunter. Es ist derselbe Chat wie in Simpel und Terminal.
- **Push-to-Talk** (Leertaste oder Orb gedrückt halten) und **Freihändig** (Sprechpausen-Erkennung mit Silero-VAD, 0.8 s Stille), mit Schalter im Gesprächsfenster.
- **Spracherkennung** mit faster-whisper (large-v3-turbo, auf der CPU, umschaltbar auf small) in einem Python-Hilfsprozess (`python/voice/worker.py`, JSON Lines).
- **Sprachausgabe** mit Piper (de_DE-thorsten-high), satzweise: Die KI spricht schon, während das Modell noch schreibt. Wiedergabe mit NAudio.
- Im Gespräch ist Thinking immer aus. Die App hängt „Antworte kurz und so, wie man spricht.“ an den Systemprompt (abschaltbar).
- Markdown wird vor dem Vorlesen entfernt. Codeblöcke liest die KI nicht vor („Den Code findest du in der Mitschrift.“).
- Unterbrechen mit `Esc`, Knopf oder Push-to-Talk-Taste.
- Schutz vor erfundenen Mitschriften: Stille geht nicht an Whisper, unsichere Stücke und typische Whisper-Erfindungen werden verworfen.
- Einstellungen → Sprache: Mikrofon, Stimme, Whisper-Modell, CPU/GPU, Push-to-Talk-Taste, Sprechpause, kurze Antworten.
- `scripts/setup-voice.ps1`: richtet Python-Umgebung (uv), Whisper-Modell und Stimme ein, mit SHA-256-Prüfung.
- „Entladen“ beendet auch den Sprach-Worker (gibt ca. 2 GB RAM frei).
- 257 Unit-Tests (vorher 213).

### Geändert

- `ChatService.SendAsync` kann einen Zusatz zum Systemprompt für eine einzelne Frage mitgeben.
- `ProcessSupervisor.Start` kann stdin/stdout umleiten (für den Python-Worker).

### Bekannt

- Unterbrechen per Stimme (Freihändig) kommt in M7.
- Freihändig hört alle Stimmen im Raum. Bei Gesprächen oder Videos im Hintergrund Push-to-Talk nehmen.
- Spracherkennung auf der GPU ist vorbereitet, aber die NVIDIA-Bibliotheken dafür sind nicht installiert.

## [0.4.0] – 2026-10-31 – Meilenstein 3: Create-Hub

### Neu

- **Create-Hub** als Tab mit vier Bereichen: Übersicht, Neue KI, Importieren, Hugging Face.
- **Übersicht**: Meine KIs, Grundmodelle (Grösse, Quantisierung, Bilder, Lizenz, Herkunft, welche KIs es nutzen) und Ollama-Modelle (nur wenn Ollama läuft). Knöpfe: Chatten, Neue KI daraus, Ladetest, Ordner öffnen, Löschen.
- **Ampel** pro Modell: passt in VRAM / teils im RAM / zu gross. Ehrlich als Schätzung bezeichnet, die Zahlen stehen im Tooltip (`FitEstimator`).
- **Assistent „Neue KI“** in 4 Schritten: Grundmodell, Name und Beschreibung, Systemprompt mit Vorlagen (Allgemein, Schule, Programmieren, Kurz und knapp), Parameter (Standard, Genau, Kreativ) mit Kontextlänge und Thinking. Speichert `kis/<id>.json` und bietet einen Test-Chat an.
- **Löschen** mit Rückfrage: KIs, Grundmodelle (mit Warnung, wenn KIs das Modell nutzen) und Ollama-Modelle (über die Ollama-API, mit Hinweis auf Open WebUI). Geladene Modelle werden vorher entladen.
- **GGUF-Import** per Drag & Drop oder Datei-Dialog, optional mit `mmproj`. Rückfrage „Kopieren oder verschieben?“, Fortschritt, geteilte Modelle. Aus dem Ollama-Ordner wird nie verschoben.
- **Aus Ollama übernehmen** im Create-Hub, danach automatisch ein **Ladetest** mit llama.cpp. Schlägt er fehl: Vorschlag, das Modell von Hugging Face zu laden.
- **Hugging Face**: Suche (nur GGUF, mit Downloads, Likes, Datum, Lizenz, Hinweis „gesperrt“ und „kein Chat-Modell“), Quantisierungen mit Grösse, Ampel und Empfehlung (Q4_K_M), Projektor wählbar.
- **Download** mit Fortschritt, Tempo und Restzeit, Pause und Fortsetzen (HTTP-Range), SHA-256-Prüfung, Platz-Prüfung, automatischer Wiederholung bei hängender Verbindung. Angefangene Downloads überleben einen Neustart.
- **Hugging-Face-Token** für gesperrte Modelle, verschlüsselt mit Windows DPAPI (`data/hf-token.bin`).
- Knopf **„Auf Hugging Face öffnen“** öffnet das Modell im Browser.
- `model.json` enthält jetzt die Sampling-Empfehlung des Herstellers aus der GGUF-Datei (`temperature`, `topP`, `topK`).
- 213 Unit-Tests (vorher 159).

### Geändert

- Die KI-Auswahl in der Kopfleiste aktualisiert sich sofort, wenn eine KI dazukommt oder gelöscht wird.
- Screenreader lesen die Chat-Titel in der Seitenleiste vor (vorher stand dort der Klassenname).

## [0.3.0] – 2026-10-30 – Meilenstein 2: Chat

## [0.3.0] – 2026-10-30 – Meilenstein 2: Chat

### Neu

- **Chat** im Chat-Tab, ersetzt das Test-Feld aus M1. Ein Chat, zwei Ansichten: Wechselt man mitten im Gespräch den Stil, bleibt der Verlauf gleich.
- **Simpel-Stil**: Nachrichten als Blasen, Markdown (Markdig mit eigenem WPF-Renderer), Codeblöcke mit Syntax-Farben (AvalonEdit) und Kopier-Knopf, Gedanken als einklappbarer Block „Nachgedacht für X Sekunden“, Knöpfe kopieren / neu erzeugen / Daumen hoch / Daumen runter / Info, letzte Nachricht bearbeiten und neu senden.
- **Terminal-Stil**: Cascadia Mono, Prompt `mael@nexus ›`, Schreibmaschinen-Effekt im Tempo des Streamings, blinkender Block-Cursor, Farben nach Bauplan, alle Befehle (`/help`, `/think on|off|show|hide`, `/ki`, `/style`, `/new`, `/clear`, `/stop`, `/stats`, `/unload`), Pfeil hoch/runter, Tab-Vervollständigung, `Strg + C`. Keine echten Shell-Befehle.
- **Seitenleiste** mit allen Chats: neu, umbenennen, löschen (mit Rückfrage), suchen (Titel und Inhalt), einklappbar.
- **Chat-Datenbank** `data/chats.db` (SQLite) mit Versionsnummer und Migrationen. Tabellen nach Bauplan, dazu `thinking_ms` und `context_tokens`.
- **Bilder anhängen** per +-Knopf oder Drag & Drop. Grau mit Hinweis, wenn die KI keine Bilder versteht. Bilder werden nach `data/attachments/` kopiert.
- **Kontext-Anzeige** (z.B. `243 / 8192 Token`). Wird der Kontext voll, fallen die ältesten Nachrichten weg, der Systemprompt bleibt. Mit Hinweis.
- **Chat-Titel** nach der ersten Antwort: ohne Thinking, kurz, abbrechbar. Ausgeschaltet: die ersten Wörter der Frage.
- **Bewertung** mit Daumen hoch/runter, gespeichert für M8.
- Thinking pro Chat, Gedanken anzeigen/verstecken für alle Chats. Statistik pro Antwort.
- Rückfragen (z.B. vor dem Löschen) im dunklen Stil der App statt als helle Windows-Meldung.
- Beim Start öffnet die App den zuletzt benutzten Chat. Öffnet man einen Chat, wechselt die KI-Auswahl zu dessen KI.
- `Strg + N` für einen neuen Chat.
- 159 Unit-Tests (vorher 94).

### Geändert

- `IInferenceBackend` hat `SupportsImagesAsync`. Bilder gehen an llama.cpp (OpenAI-Format) und Ollama (`images`).
- `EngineManager` kennt alle laufenden Anfragen: „Entladen“ bricht auch eine Titel-Erzeugung ab.
- `PromptBuilder` entfernt; `ContextBudget` baut die Nachrichten jetzt (mit Kürzung).
- Symbole in `Glyphs.cs` stehen als lesbare Codes (``) statt als unsichtbare Zeichen.

### Entfernt

- Das vorläufige Test-Feld aus M1.

## [0.2.0] – 2026-10-30 – Meilenstein 1: Engines

### Neu

- `scripts/setup-engines.ps1` lädt llama.cpp b11960 (= v0.8.0, CUDA 13.4 für RTX 50) nach `engines/llama.cpp/`, mit Prüfung der SHA-256-Prüfsummen. `-Version latest` holt das neueste Release.
- Eigene Engine **llama.cpp**: Die App startet `llama-server` pro Modell, wartet bis er bereit ist, wärmt ihn auf und streamt die Antworten. Entladen = Prozess beenden.
- Zweite Engine **Ollama** über die HTTP-API, nur wenn Ollama läuft. Ohne Ollama zeigt die App einen klaren Hinweis.
- Gemeinsame Schnittstelle `IInferenceBackend` und `EngineManager`: immer nur ein Modell geladen, Laden bei Bedarf, automatisches Entladen nach „Geladen halten“ (Standard 5 Minuten).
- Thinking pro Frage ein und aus, für beide Modellfamilien ausdrücklich gesetzt. Gedanken getrennt von der Antwort.
- Abbrechen einer Antwort (Knopf „Stopp“ oder `Esc`).
- **Ressourcen-Anzeige**: VRAM (über NVML) und RAM, alle 2 Sekunden, gelb ab 90 %.
- Knopf **Entladen** in der Kopfleiste. Leuchtet, solange ein Modell geladen ist.
- **KI-Auswahl** mit Engine-Schild und Status-Punkt. Standard-KI im Zahnrad einstellbar.
- **Import aus Ollama per Hardlink** (kein doppelter Speicherplatz, Ollama-Dateien bleiben unverändert). `model.json` mit Infos aus dem GGUF-Kopf.
- Vier KIs: Mael-KI und Qwen schnell, je für llama.cpp und Ollama.
- **Test-Feld** im Chat-Tab (vorläufig bis M2).
- Hilfsprozesse hängen an einem Windows Job Object: Stürzt die App ab, endet auch llama-server.
- `Start-KI-Nexus.bat` bietet den Download von llama.cpp an, wenn er fehlt.
- Messwerte beider Engines und Antworten auf die offenen Fragen in `docs/02-Engines.md`.
- 94 Unit-Tests (vorher 39).

### Geändert

- Kopfleiste kompakter, damit sie auch bei 1100 Pixel Breite passt: VRAM und RAM stehen übereinander, „Entladen“ ist ein Symbol-Knopf.
- `SettingsJson` heisst jetzt `JsonDefaults`, weil auch KI-Profile und `model.json` es nutzen.

## [0.1.0] – 2026-10-30 – Meilenstein 0: Gerüst

### Neu

- Solution `KI-Nexus.sln` mit den Projekten `KiNexus.App` (WPF), `KiNexus.Core`, `KiNexus.Engines` und zwei Testprojekten.
- Ordnerstruktur nach Bauplan, `.gitignore` (ohne `models/`, `data/`, `engines/`, `python/.venv/`).
- Theme dunkel mit Cyan: Farben, Schriften, Stile für Knöpfe, Felder, Auswahllisten, Schalter, Tabs, Bildlaufleisten und Hinweise.
- Hauptfenster mit eigener, dunkler Titelleiste und den Tabs Chat, Feineinstellungen, Training, System-Prompt und Create-Hub. Jeder Tab zeigt „Kommt in Meilenstein …“.
- Kopfleiste mit KI-Auswahl, Stil-Umschalter (nur im Chat-Tab), Platz für die Ressourcen-Anzeige, Knopf „Entladen“ und Zahnrad. KI-Auswahl, Ressourcen und „Entladen“ sind noch ohne Funktion (M1).
- Einstellungs-Dialog: Akzentfarbe (wirkt sofort), Standard-Stil, Engine-Reihenfolge, Ordner, Ports, Titel-Erzeugung, Open-WebUI-Optionen. Mit Prüfung der Eingaben.
- Einstellungen in `data/settings.json`: sicheres Speichern, Standardwerte, Korrektur ungültiger Werte, Sicherung einer kaputten Datei.
- Fenstergrösse, Lage und letzter Tab bleiben nach dem Neustart erhalten.
- Logging mit Serilog nach `data/logs/` (eine Datei pro Tag, 14 Tage).
- Tastenkürzel `Strg + 1` bis `5` (Tabs) und `Strg + ,` (Einstellungen).
- `Start-KI-Nexus.bat`: baut bei Bedarf und startet die App per Doppelklick.
- App-Icon.
- Doku-Gerüst in `docs/` (00 bis 09).
- 39 Unit-Tests für Pfade, Einstellungen, Farben, Fensterlage und Ports.
