<#
.SYNOPSIS
    Prüft und richtet alles ein, was KI-Nexus zum Starten braucht. Läuft bei jedem Start (Start-KI-Nexus.bat) und nach install.ps1.

.DESCRIPTION
    Selbst installieren muss man nur das .NET 10 SDK. Den Rest holt dieses Skript:
    1. .NET 10 SDK prüfen (fehlt es: KN-100 / KN-101, nichts wird installiert)
    2. Freien Speicherplatz prüfen (mind. 3 GB, sonst KN-104)
    3. llama.cpp: den passenden Build laden oder prüfen (scripts\setup-engines.ps1: CUDA für NVIDIA, Vulkan für AMD/Intel,
       sonst CPU; Fehler KN-300 bis KN-303)
    4. uv (Python-Werkzeug für Open WebUI, Training und Video) laden, falls es fehlt (ca. 20 MB; Fehler KN-400)
    5. Hinweis, wenn keine brauchbare Grafikkarte da ist (KN-310, nur beim ersten Einrichten)

    Ist alles schon da, dauert es ein bis zwei Sekunden (Prüfung der Grafikkarte).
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

# 3. llama.cpp: der passende Build (CUDA für NVIDIA, Vulkan für AMD/Intel, sonst CPU).
#    Ist schon einer da, prüft setup-engines.ps1 nur, ob er noch zum Laptop passt (z.B. Ordner auf einen anderen Laptop kopiert).
$versionFile = Join-Path $root "engines\llama.cpp\version.json"
$engineArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PSScriptRoot "setup-engines.ps1"))
if ($script:KnNoPopup) { $engineArgs += "-NoPopup" }
if ($firstSetup) {
    Write-Host "llama.cpp fehlt noch, lade den passenden Build (23 MB bis 560 MB, einmalig) ..."
}
& powershell.exe @engineArgs
# setup-engines.ps1 zeigt seine Meldung selbst und endet mit der Nummer des Codes.
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Ältere Installationen kennen die Liste der Modell-Architekturen noch nicht (für klare Meldungen beim Laden).
if ((Test-Path $versionFile) -and -not ((Get-Content $versionFile -Raw) -match '"architectures"')) {
    & powershell.exe @($engineArgs + "-OnlyArchitectures")
}

# 4. uv
Install-KnUv

# 5. Nur Hinweis: Ohne brauchbare Grafikkarte (CPU-Build) rechnet llama.cpp auf dem Prozessor. Das geht, ist aber langsam.
if ($firstSetup -and (Test-Path $versionFile) -and ((Get-Content $versionFile -Raw) -match '"backend":\s*"cpu"')) {
    Show-KnError "KN-310" "KI-Nexus läuft trotzdem, aber Antworten kommen deutlich langsamer. Video, Bild und Training brauchen eine NVIDIA-Grafikkarte." -Warning
}

Write-KnLog "Einrichten ok (SDK $sdk)"
exit 0
