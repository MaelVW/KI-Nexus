<#
.SYNOPSIS
    Richtet die Stimmen ein (Stimmen-Tab): Chatterbox Multilingual v3 von Resemble AI (MIT), mit Stimmen klonen.

.DESCRIPTION
    1. Legt mit uv die Python-Umgebung python\stimmen\.venv an: PyTorch 2.11 mit CUDA 13.0 und Chatterbox
       (ca. 2.5 GB Download).
    2. Lädt das Modell von Hugging Face (ResembleAI/chatterbox, ca. 3.2 GB) nach models\voice\chatterbox.
    3. Prüft, ob PyTorch die Grafikkarte findet (ohne NVIDIA rechnet Chatterbox auf dem Prozessor, langsam).
    Nichts wird systemweit installiert. python\stimmen\.venv\ und models\voice\chatterbox\ kann man jederzeit löschen.

.EXAMPLE
    .\scripts\setup-stimmen.ps1
#>
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "lib\fehlercodes.ps1")
# Fehler zeigen eine Windows-Meldung mit Code (Liste: docs\13-Fehlercodes.md).
trap { Stop-KnFromError $_ "KN-530" }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Root = Split-Path -Parent $PSScriptRoot
$StimmenDir = Join-Path $Root "python\stimmen"
$ModelDir = Join-Path $Root "models\voice\chatterbox"
$Python = Join-Path $StimmenDir ".venv\Scripts\python.exe"

# ---------------------------------------------------------------- 1. Python-Umgebung

Write-Host "1/3  Python-Umgebung für die Stimmen (uv, ca. 2.5 GB) ..."
Install-KnUv
Push-Location $StimmenDir
try {
    uv sync --python 3.12
    if ($LASTEXITCODE -ne 0) { throw "uv sync ist fehlgeschlagen." }
}
finally { Pop-Location }

# ---------------------------------------------------------------- 2. Modell

Write-Host "2/3  Chatterbox Multilingual v3 (ca. 3.2 GB) nach models\voice\chatterbox ..."
$files = '["ve.pt", "t3_mtl23ls_v3.safetensors", "s3gen.pt", "grapheme_mtl_merged_expanded_v1.json", "conds.pt", "Cangjie5_TC.json"]'
$code = @"
import json, sys, time
from huggingface_hub import snapshot_download
files = json.loads(sys.argv[2])
for attempt in range(1, 4):
    try:
        snapshot_download('ResembleAI/chatterbox', local_dir=sys.argv[1], allow_patterns=files)
        break
    except Exception as error:
        print(f'  Versuch {attempt} fehlgeschlagen: {error}')
        if attempt == 3:
            raise
        time.sleep(5)
"@
$env:HF_HUB_DISABLE_PROGRESS_BARS = "1"
& $Python -c $code $ModelDir $files
if ($LASTEXITCODE -ne 0) { throw "Das Modell konnte nicht geladen werden (Internet?). Nochmals starten, es geht dort weiter." }

# ---------------------------------------------------------------- 3. Grafikkarte

Write-Host "3/3  Prüfe die Grafikkarte ..."
$gpu = & $Python -c "import torch; print(torch.cuda.get_device_name(0) if torch.cuda.is_available() else '')"
if ($gpu) {
    Write-Host "  Chatterbox rechnet auf: $gpu (ca. 4 GB Grafikspeicher)."
}
else {
    Write-Warning "PyTorch findet keine NVIDIA-Grafikkarte. Chatterbox läuft dann auf dem Prozessor (deutlich langsamer). Im Stimmen-Tab den Schalter 'Grafikkarte' ausschalten."
}

Write-KnLog "setup-stimmen.ps1 fertig (GPU: $gpu)"
Write-Host ""
Write-Host "Fertig. Im Tab Stimmen kannst du jetzt sprechen lassen und eigene Stimmen anlegen."
