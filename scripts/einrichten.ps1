<#
.SYNOPSIS
    Prüft und richtet alles ein, was KI-Nexus zum Starten braucht. Läuft bei jedem Start (Start-KI-Nexus.bat) und nach install.ps1.

.DESCRIPTION
    Selbst installieren muss man nur das .NET 10 SDK. Den Rest holt dieses Skript:
    1. .NET 10 SDK prüfen (fehlt es: KN-100 / KN-101, nichts wird installiert)
    2. Freien Speicherplatz prüfen (mind. 3 GB, sonst KN-104)
    3. llama.cpp laden, falls es fehlt (scripts\setup-engines.ps1, ca. 560 MB; Fehler KN-300 bis KN-302)
    4. uv (Python-Werkzeug für Open WebUI, Training und Video) laden, falls es fehlt (ca. 20 MB; Fehler KN-400)
    5. Hinweis, wenn keine NVIDIA-Grafikkarte da ist (KN-310, nur beim ersten Einrichten)

    Ist alles schon da, dauert es weniger als eine Sekunde.
    Sprache, Training und Video bleiben Extra-Schritte (mehrere GB), die App bietet sie an.

    Exit-Code 0 = alles bereit, sonst die Nummer des Fehlercodes (z.B. 101 für KN-101).

.PARAMETER NoPopup
    Keine Windows-Meldung, nur Text (für KI-Assistenten und Skripte).
.PARAMETER Melde
    Nur die Meldung für diesen Code zeigen und mit seinem Exit-Code enden (für Start-KI-Nexus.bat, z.B. -Melde KN-102).
.PARAMETER Detail
    Zusatztext zur Meldung bei -Melde.
#>
param(
    [switch]$NoPopup,
    [string]$Melde = "",
    [string]$Detail = ""
)
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "lib\fehlercodes.ps1")
if ($NoPopup) { $script:KnNoPopup = $true }

trap { Stop-KnFromError $_ "KN-900" }

if ($Melde) { Stop-KnError $Melde $Detail }

$root = Split-Path -Parent $PSScriptRoot

# 1. .NET
$sdk = Assert-KnDotnet

# 2. Speicherplatz (nur beim ersten Einrichten wirklich nötig, die Prüfung kostet nichts)
$llamaExe = Join-Path $root "engines\llama.cpp\llama-server.exe"
$firstSetup = -not (Test-Path $llamaExe)
if ($firstSetup) { Assert-KnFreeSpace $root 3 }

# 3. llama.cpp
if ($firstSetup) {
    Write-Host "llama.cpp fehlt noch, lade es (ca. 560 MB, einmalig) ..."
    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PSScriptRoot "setup-engines.ps1"))
    if ($script:KnNoPopup) { $arguments += "-NoPopup" }
    & powershell.exe @arguments
    # setup-engines.ps1 zeigt seine Meldung selbst und endet mit der Nummer des Codes.
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# 4. uv
Install-KnUv

# 5. NVIDIA (nur Hinweis): ohne Grafikkarte rechnet llama.cpp auf dem Prozessor, das geht, ist aber langsam.
if ($firstSetup -and -not (Get-Command nvidia-smi -ErrorAction SilentlyContinue)) {
    Show-KnError "KN-310" "KI-Nexus läuft trotzdem, aber Antworten kommen deutlich langsamer. Video und Bild brauchen eine NVIDIA-Grafikkarte." -Warning
}

Write-KnLog "Einrichten ok (SDK $sdk)"
exit 0
