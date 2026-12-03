# Schnellfenster

**Strg+Alt+K** öffnet überall (auch wenn KI-Nexus im Hintergrund ist) ein kleines Fenster. Es fasst drei Ideen aus dem Bauplan zusammen: Schnellstarter, Zwischenablage-KI und Bildschirm-Frage.

- **Fragen:** tippen, Enter. Antwortet die geladene KI (sonst die Standard-KI). Nichts wird als Chat gespeichert.
- **Übersetzen, Kürzen, Umformulieren:** nehmen den kopierten Text (zuerst Strg+C im anderen Programm).
- **Bildschirm mitschicken:** macht beim Senden ein Bildschirmfoto (ohne das Schnellfenster), nur auf Klick und nur bei KIs, die Bilder verstehen. Das Foto wird danach gelöscht.
- **Antwort kopieren**, dann im anderen Programm einfügen. Esc schliesst.

Ist Strg+Alt+K schon von einem anderen Programm belegt, steht das im Log und das Kürzel fehlt.
Code: `src/KiNexus.App/Views/QuickWindow.cs`.
