<#
.SYNOPSIS
    Richtet das Tool "Code ausführen" ein: eigene Python-Umgebung mit numpy, pandas, matplotlib, openpyxl, scipy und sympy.

.DESCRIPTION
    Legt mit uv die Umgebung python\code\.venv an (ca. 300 MB). Nichts wird systemweit installiert.
    python\code\.venv\ kann man jederzeit löschen und mit diesem Skript neu anlegen.

.EXAMPLE
    .\scripts\setup-code.ps1
#>
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "lib\fehlercodes.ps1")
# Fehler zeigen eine Windows-Meldung mit Code (Liste: docs\13-Fehlercodes.md).
trap { Stop-KnFromError $_ "KN-550" }

$Root = Split-Path -Parent $PSScriptRoot
$CodeDir = Join-Path $Root "python\code"
Assert-KnFreeSpace $CodeDir 1

Write-Host "1/2  Python-Umgebung für Code (uv, ca. 300 MB) ..."
Install-KnUv
Push-Location $CodeDir
try {
    uv sync --python 3.12
    if ($LASTEXITCODE -ne 0) { throw "uv sync ist fehlgeschlagen." }
}
finally { Pop-Location }

Write-Host "2/2  Kurzer Test ..."
$python = Join-Path $CodeDir ".venv\Scripts\python.exe"
& $python -I -c "import numpy, pandas, matplotlib, scipy, sympy; print('ok')"
if ($LASTEXITCODE -ne 0) { throw "Die Bibliotheken lassen sich nicht laden." }

Write-Host ""
Write-Host "Fertig. In KI-Nexus im Chat über + -> Recherche das Tool Code ausführen einschalten."
