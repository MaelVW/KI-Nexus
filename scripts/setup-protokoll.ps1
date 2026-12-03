<#
.SYNOPSIS
    Richtet das Protokoll ein (Bauplan N4): Sprecher trennen mit sherpa-onnx (Apache 2.0), ohne Konto bei Hugging Face.

.DESCRIPTION
    Braucht zuerst die Sprache (scripts\setup-voice.ps1: Python-Umgebung und Whisper).
    1. Installiert sherpa-onnx in python\.venv (uv sync --extra protokoll, ca. 30 MB).
    2. Lädt zwei Modelle nach models\voice\sprecher (zusammen ca. 45 MB, mit Prüfsumme):
       - segmentation.onnx: pyannote segmentation 3.0 (MIT), findet, wann jemand spricht und wann der Sprecher wechselt.
       - embedding.onnx: 3D-Speaker ERes2Net (Apache 2.0), erkennt, welche Stimme zu wem gehört.
    Ohne diese Teile geht das Protokoll trotzdem, nur alles als „Sprecher 1“.
    Wieder entfernen: den Ordner models\voice\sprecher löschen und scripts\setup-voice.ps1 nochmals ausführen.
#>
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$PythonDir = Join-Path $Root "python"
$Target = Join-Path $Root "models\voice\sprecher"
$Release = "https://github.com/k2-fsa/sherpa-onnx/releases/download"

if (-not (Test-Path (Join-Path $PythonDir ".venv\Scripts\python.exe"))) {
    throw "Zuerst die Sprache einrichten: .\scripts\setup-voice.ps1"
}

Write-Host "1/2  sherpa-onnx in die Python-Umgebung (uv) ..."
Push-Location $PythonDir
try {
    uv sync --python 3.12 --extra protokoll
    if ($LASTEXITCODE -ne 0) { throw "uv sync ist fehlgeschlagen." }
}
finally { Pop-Location }

function Get-Checked([string]$Url, [string]$OutFile, [string]$Sha) {
    if ((Test-Path $OutFile) -and (Get-FileHash $OutFile).Hash -eq $Sha) { return }
    Invoke-WebRequest -Uri $Url -OutFile $OutFile -UseBasicParsing
    if ((Get-FileHash $OutFile).Hash -ne $Sha) {
        Remove-Item $OutFile -Force
        throw "Prüfsumme falsch: $Url. Nochmals versuchen."
    }
}

Write-Host "2/2  Modelle nach $Target (ca. 45 MB) ..."
New-Item -ItemType Directory -Force -Path $Target | Out-Null
$archive = Join-Path $Target "segmentation.tar.bz2"
Get-Checked "$Release/speaker-segmentation-models/sherpa-onnx-pyannote-segmentation-3-0.tar.bz2" $archive "24615EE884C897D9D2BA09BB4D30DA6BB1B15E685065962DB5B02E76E4996488"
$unpack = Join-Path $Target "entpacken"
New-Item -ItemType Directory -Force -Path $unpack | Out-Null
tar -xjf $archive -C $unpack
if ($LASTEXITCODE -ne 0) { throw "Das Archiv liess sich nicht entpacken." }
Copy-Item (Join-Path $unpack "sherpa-onnx-pyannote-segmentation-3-0\model.onnx") (Join-Path $Target "segmentation.onnx") -Force
Copy-Item (Join-Path $unpack "sherpa-onnx-pyannote-segmentation-3-0\LICENSE") (Join-Path $Target "LICENSE-segmentation.txt") -Force
Remove-Item $unpack, $archive -Recurse -Force
Get-Checked "$Release/speaker-recongition-models/3dspeaker_speech_eres2net_base_sv_zh-cn_3dspeaker_16k.onnx" (Join-Path $Target "embedding.onnx") "F1EE61BE04000B50392A63442E5DD9FEAEA7E81DDDD494D3647CF1C3D88A1498"

Write-Host ""
Write-Host "Protokoll ist eingerichtet. Im Chat: Tool „Protokoll“ (unter Gedächtnis)." -ForegroundColor Green
