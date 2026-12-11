# Bauplan: Mech-Spiel (eigenes Projekt)

**Wunsch von Mael (11.12.2026).** Ein Mech-Spiel nach dem Vorbild der Spielmechanik von MechWarrior 5, ergänzt mit Ideen aus anderen Spielen und eigenen Anpassungen. Du bist der **Pilot**, eine kleine lokale KI ist das **Bordsystem** des Mechs. Status: 📝 freigegeben, M0 startet. **Projektname: „Lost in Space“**, eigenes Repository (Ordner `C:\Users\mael\ki\Lost-in-Space`).

## Entscheide (Mael, 11.12.2026)

| Frage | Entscheid |
|---|---|
| Projekt | **Komplett getrennt von KI-Nexus**, eigenes Projekt. Es nutzt aber die **Mechaniken und den Code von KI-Nexus** (llama.cpp-Anbindung, Unter-Chat, JSON-Schema-Antworten, Tool-Ablauf, Bedienfelder als JSON), damit nichts doppelt neu programmiert werden muss |
| KI | **Ein sehr kleines Modell wird mit dem Spiel installiert**, fest dabei, damit niemand irgendein Modell installieren muss (Kandidat: Qwen3 1.7B, vor dem Bau prüfen; Grösse/Lizenz klären). Es hat nur Zugriff auf das Spiel |
| Engine | **Unity** (Mael hat Unity). Grössere Karten und deutlich bessere Grafik als die Arena (three.js) |
| Reihenfolge | Etappen wie vorgeschlagen (siehe unten). **Zuerst allein gegen Computer-Gegner**, Netzspiel mit Freunden später |
| Steuerung | **Der Mensch steuert selbst** (fahren, Torso, Waffengruppen). **Die KI darf manche Waffensysteme selbst abfeuern** (z.B. Raketen mit Zielerfassung, Abwehrsysteme) |
| Eingabe | **Primär W/A/S/D + Maus.** **Joystick-Unterstützung wie bei MechWarrior** (Fluggerät/HOTAS) ist erwünscht, aber **sekundär und erst später** |
| Projektname | **„Lost in Space“**, **eigenes Repository** (Entscheid 11.12.2026) |
| Mitgeliefertes Modell | **Möglichst klein**, Wahl durch Claude. Weitergeben ist erlaubt, nicht kommerziell (nichts wird verkauft). Lizenz muss Weitergabe erlauben (z.B. Apache 2.0). Vorschlag: **Qwen3 1.7B** (Apache 2.0), notfalls **Qwen3 0.6B**; vor dem Bau Lizenz und Grösse prüfen |
| KI feuert selbst | **Raketen mit Aufschaltung** und **Raketenabwehr**. Ausserdem verwaltet die KI die **Schildprojektoren** (Schilde) |
| Name „Atlas“ | **Ein Mech heisst „Atlas“** (Maels Tribut an das Spiel; der Name ist ein allgemeines Wort). Nur der Name, **nicht** das Aussehen, die Werte oder Grafiken des Originals |
| Urheberrecht | Mechaniken dürfen ähnlich sein. Keine Namen (ausser „Atlas“), Designs, Logos, Grafiken, Texte oder Töne aus MechWarrior/BattleTech. Modelle **selbst in Blender** oder **CC0** (z.B. Quaternius, Kenney, Poly Haven) |

## Grundidee: Pilot und Bordsystem

Lokale Modelle brauchen 0.3 bis 3 Sekunden pro Antwort, ein Mech braucht 60 Befehle pro Sekunde. Darum drei Ebenen:

| Wer | Macht was | Takt |
|---|---|---|
| **Pilot (Mensch)** | Fahren (W/A/S/D), Torso drehen und zielen (Maus), Waffengruppen auslösen, Befehle an das Bordsystem | sofort |
| **Steuer-Code** („Reflexe“, fest programmiert) | Gangart, Gleichgewicht, Schritte (IK), Waffen nachführen, Kollision | 60 Hz |
| **KI (Bordsystem)** | Ziele erkennen, **Freund/Feind selbst unterscheiden**, Ziele erfassen und priorisieren, Raketen aufschalten, **manche Waffen selbst abfeuern**, Hitze/Energie verwalten, Schadensbericht, Lageeinschätzung | 1–2 Mal pro Sekunde |

- **Die KI kennt die Wahrheit nicht.** Sie bekommt nur ihre Sensoren: Kontakte mit Richtung, Entfernung, Wärmesignatur, Grösse, Bewegung und Transponder-Antwort (kann fehlen oder gefälscht sein). Daraus schliesst sie selbst auf Freund oder Feind. Irrtümer sind möglich.
- **Bedienfelder statt Bildschirmfotos:** Die KI liest Bedienfelder als JSON (Sensoren, Ziele, Waffen, Hitze, Schäden, Munition) und antwortet nach JSON-Schema mit Aktionen, z.B. `ziel_erfassen("K3")`, `aufschalten`, `feuern("Raketen")`, `kuehlung("hoch")`, `meldung("…")`. Später optional eine kleine „Zielkamera“ für KIs mit Bildverständnis.
- **Grünes Terminal-Panel im Cockpit:** sieht aus wie das Terminal von KI-Nexus. Dort gibt die KI **Durchsagen und Einschätzungen**: „Feind auf 2 Uhr“, „Torso links schwer beschädigt“, „Hitze kritisch“, „Rückzug empfohlen“ usw. Zusätzlich zu den normalen Cockpit-Anzeigen (Systemapparaturen).

## Hangar

- Mech ausrüsten wie bei MechWarrior: Rumpfteile mit eigener Panzerung (Beine, Torso links/Mitte/rechts, Arme, Kopf), **Steckplätze für Waffen** nach Typ (Energie, Ballistik, Raketen), **Tonnage**, **Hitze und Kühlkörper**, Munition, Panzerung verteilen, Lackierung.
- **Verschiedene Mech-Varianten** (leicht, mittel, schwer, sehr schwer), darunter der **„Atlas“**. Eigene Designs und Werte.
- Modelle: selbst in Blender (Gelenke für Gehen) und CC0-Bausätze.

## Etappen (Reihenfolge von Mael bestätigt)

| Etappe | Inhalt |
|---|---|
| **M0** | Unity-Projekt, ein Mech läuft auf einer grösseren Karte, Pilot steuert (W/A/S/D + Maus), zwei Waffen, einfache Computer-Gegner |
| **M1** | Bordsystem: kleines Modell fest dabei (llama.cpp wie in KI-Nexus), Sensor-Bedienfelder als JSON, Freund/Feind-Erkennung, Zielerfassung, Aufschalten, KI feuert erlaubte Waffen, Hitze; grünes Terminal-Panel mit Durchsagen |
| **M2** | Hangar: Mech-Varianten (inkl. „Atlas“), Teile, Steckplätze, Tonnage, Hitze, Lackierung |
| **M3** | Missionen, mehrere Karten, Gegner-KI (schnell, fest programmiert) |
| **M4** | Netzspiel mit Freunden |
| **M5** | Grafik-Feinschliff; **Joystick-/HOTAS-Unterstützung** (sekundär, später) |

## Offen (vor M0 klären)

- Grafikziel für 8 GB VRAM (Spiel und Modell gleichzeitig).
- Wie llama.cpp mit dem Spiel mitgeliefert wird.
