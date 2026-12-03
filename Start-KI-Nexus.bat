@echo off
rem KI-Nexus per Doppelklick starten (wie die Desktop-Verknüpfung).
rem scripts\starten.ps1 zeigt ein kleines Startfenster mit dem Logo, richtet ein (scripts\einrichten.ps1),
rem baut die App, falls sich etwas geändert hat, und startet sie. Dieses Fenster schliesst sich sofort.
rem Fehler kommen als Windows-Meldung mit Code KN-xxx (Liste: docs\13-Fehlercodes.md), der Build-Log steht in data\logs\build.log.

start "" powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0scripts\starten.ps1"
