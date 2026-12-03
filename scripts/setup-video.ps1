<#
.SYNOPSIS
    Richtet Video ein (Bauplan Video): ComfyUI mit ComfyUI-GGUF und eigener Python-Umgebung, auf Wunsch die Modelle.

.DESCRIPTION
    1. Lädt ComfyUI (feste Version) und den Zusatz ComfyUI-GGUF (fester Commit) nach engines\comfyui.
       Kein ComfyUI-Manager: Der würde fremden Code per Klick installieren.
    2. Legt mit uv die Python-Umgebung engines\comfyui\.venv an (Pakete: python\video\pyproject.toml).
       PyTorch ist dieselbe Version wie beim Training. Liegt sie schon im uv-Cache, kostet das kaum Platz.
    3. Schreibt engines\comfyui\kinexus-paths.yaml (dort findet ComfyUI die Modelle).
    4. Nur mit -Models: lädt das offizielle LTX-2.3 (distilled, Q4_K_M) mit Text-Encoder und VAEs, zusammen ca. 24 GB.
       Nur mit -Companions: nur Text-Encoder, Projektion und VAEs (ca. 11 GB), z.B. für ein Videomodell von Hugging Face.
       Nur mit -Images: lädt das Bildmodell (Bauplan Bild) mit Text-Encoder und VAE nach models\image.
       Nur mit -ImageTools: lädt BiRefNet und Real-ESRGAN (zusammen ca. 0.5 GB) für N3 nach models\image.
       Nur mit -Music: lädt ACE-Step 1.5 Turbo (Musik, Mixer-Tab) mit Planer 1.7B, Text-Encoder und VAE nach models\music (ca. 10 GB).
       Jede Datei wird mit ihrer SHA-256-Prüfsumme geprüft. Abgebrochene Downloads gehen beim nächsten Mal weiter.
    5. Prüft, ob PyTorch die Grafikkarte findet.
    Nichts wird systemweit installiert. engines\comfyui\ und models\video\ kann man jederzeit löschen.

.EXAMPLE
    .\scripts\setup-video.ps1
.EXAMPLE
    .\scripts\setup-video.ps1 -Models
.EXAMPLE
    .\scripts\setup-video.ps1 -Companions
.EXAMPLE
    .\scripts\setup-video.ps1 -Images
.EXAMPLE
    .\scripts\setup-video.ps1 -ImageTools
.EXAMPLE
    .\scripts\setup-video.ps1 -Music
.EXAMPLE
    .\scripts\setup-video.ps1 -Model3D
    .\scripts\setup-video.ps1 -Model3DMulti   (3D aus mehreren Ansichten, Hunyuan3D-2mv, ca. 4.9 GB)
#>
param(
    [switch]$Models,
    [switch]$Companions,
    [switch]$Images,
    [switch]$ImageTools,
    [switch]$Music,
    [switch]$Model3D,
    [switch]$Model3DMulti,
    # Tencent-Lizenz für Hunyuan3D schon bestätigt (sonst fragt das Skript im Terminal)
    [switch]$TencentLizenzOk
)
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "lib\fehlercodes.ps1")
# Fehler zeigen eine Windows-Meldung mit Code (Liste: docs\13-Fehlercodes.md).
trap { Stop-KnFromError $_ "KN-520" }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# Feste Versionen (in V0 getestet, siehe docs\10-Video.md).
$ComfyVersion = "v0.43.0"
$GgufCommit = "6ea2651e7df66d7585f6ffee804b20e92fb38b8a"

$Root = Split-Path -Parent $PSScriptRoot
$ComfyDir = Join-Path $Root "engines\comfyui"
$VideoDir = Join-Path $Root "python\video"
$ModelsDir = Join-Path $Root "models\video"
$ImageDir = Join-Path $Root "models\image"
$MusicDir = Join-Path $Root "models\music"
$Marker = Join-Path $ComfyDir "version.txt"
$Wanted = "ComfyUI $ComfyVersion, ComfyUI-GGUF $GgufCommit"

# ---------------------------------------------------------------- 1. ComfyUI und ComfyUI-GGUF

Write-Host "1/5  ComfyUI $ComfyVersion und ComfyUI-GGUF ..."
if ((Test-Path $Marker) -and ((Get-Content $Marker -Raw).Trim() -eq $Wanted)) {
    Write-Host "  Schon da."
}
else {
    $temp = Join-Path $env:TEMP "kinexus-comfyui"
    if (Test-Path $temp) { Remove-Item $temp -Recurse -Force }
    New-Item -ItemType Directory -Path $temp | Out-Null
    Write-Host "  Lade ComfyUI (ca. 13 MB) ..."
    Invoke-WebRequest -Uri "https://github.com/Comfy-Org/ComfyUI/archive/refs/tags/$ComfyVersion.zip" -OutFile (Join-Path $temp "comfyui.zip") -UseBasicParsing
    Write-Host "  Lade ComfyUI-GGUF ..."
    Invoke-WebRequest -Uri "https://github.com/city96/ComfyUI-GGUF/archive/$GgufCommit.zip" -OutFile (Join-Path $temp "gguf.zip") -UseBasicParsing
    Expand-Archive -Path (Join-Path $temp "comfyui.zip") -DestinationPath (Join-Path $temp "comfyui")
    Expand-Archive -Path (Join-Path $temp "gguf.zip") -DestinationPath (Join-Path $temp "gguf")

    # Alte Version weg, die Python-Umgebung bleibt (spart den Neuaufbau).
    if (Test-Path $ComfyDir) {
        Get-ChildItem $ComfyDir -Force | Where-Object { $_.Name -ne ".venv" } | Remove-Item -Recurse -Force
    }
    else {
        New-Item -ItemType Directory -Path $ComfyDir | Out-Null
    }
    $source = Get-ChildItem (Join-Path $temp "comfyui") -Directory | Select-Object -First 1
    Copy-Item (Join-Path $source.FullName "*") $ComfyDir -Recurse -Force
    $gguf = Get-ChildItem (Join-Path $temp "gguf") -Directory | Select-Object -First 1
    Copy-Item $gguf.FullName (Join-Path $ComfyDir "custom_nodes\ComfyUI-GGUF") -Recurse
    Set-Content -Path $Marker -Value $Wanted -Encoding ascii
    Remove-Item $temp -Recurse -Force
    Write-Host "  ComfyUI liegt in $ComfyDir"
}

# ---------------------------------------------------------------- 2. Python-Umgebung

Write-Host "2/5  Python-Umgebung (uv) ..."
# Fehlt uv, wird es geladen (KN-400 bei einem Fehler).
Install-KnUv
$env:UV_PROJECT_ENVIRONMENT = Join-Path $ComfyDir ".venv"
$env:UV_LINK_MODE = "hardlink"
Push-Location $VideoDir
# uv und curl schreiben Fortschritt auf stderr. Das ist kein Fehler, darum zählt nur der Exit-Code.
$ErrorActionPreference = "Continue"
try {
    uv sync --python 3.12
    if ($LASTEXITCODE -ne 0) { throw "uv sync ist fehlgeschlagen." }
}
finally {
    $ErrorActionPreference = "Stop"
    Pop-Location
    Remove-Item Env:\UV_PROJECT_ENVIRONMENT, Env:\UV_LINK_MODE -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------- 3. Modell-Pfade

Write-Host "3/5  Modell-Pfade für ComfyUI ..."
# Bildbearbeitung (N3) nutzt die in ComfyUI eingebauten Knoten. Ein früherer eigener Knoten wird entfernt.
$oldNode = Join-Path $ComfyDir "custom_nodes\KiNexusImageTools"
if (Test-Path $oldNode) { Remove-Item -LiteralPath $oldNode -Recurse -Force }

foreach ($folder in @("diffusion_models", "text_encoders", "vae", "latent_upscale_models", "loras")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $ModelsDir $folder) | Out-Null
}
$base = $ModelsDir.Replace("\", "/")
$yaml = @"
# Von KI-Nexus geschrieben (bei jedem Start von ComfyUI). Hier sucht ComfyUI die Modelle.
kinexus:
  base_path: "$base"
  is_default: true
  diffusion_models: diffusion_models
  text_encoders: text_encoders
  vae: vae
  checkpoints: vae
  latent_upscale_models: latent_upscale_models
  loras: loras
"@
[IO.File]::WriteAllText((Join-Path $ComfyDir "kinexus-paths.yaml"), $yaml + "`n", (New-Object Text.UTF8Encoding($false)))

# ---------------------------------------------------------------- 4. Modelle (nur mit -Models)

$ltx = "https://huggingface.co/unsloth/LTX-2.3-GGUF/resolve/main"
$gemma = "https://huggingface.co/unsloth/gemma-3-12b-it-qat-GGUF/resolve/main"
$videoFiles = @(
    @{ Folder = "diffusion_models"; Name = "ltx-2.3-22b-distilled-1.1-Q4_K_M.gguf"; Url = "$ltx/distilled-1.1/ltx-2.3-22b-distilled-1.1-Q4_K_M.gguf"; Gb = 13.2; Sha = "5d09efdc0b8ec2054c44a05366cd7c6634ffa333b379b1f8baf018a78974b73d" },
    @{ Folder = "text_encoders"; Name = "gemma-3-12b-it-qat-UD-Q4_K_XL.gguf"; Url = "$gemma/gemma-3-12b-it-qat-UD-Q4_K_XL.gguf"; Gb = 6.9; Sha = "da98f81c86916ed1c76b3eeda56b25cb7b8352b01093e2edb8028110fe2cb53b" },
    @{ Folder = "text_encoders"; Name = "ltx-2.3-22b-distilled_embeddings_connectors.safetensors"; Url = "$ltx/text_encoders/ltx-2.3-22b-distilled_embeddings_connectors.safetensors"; Gb = 2.2; Sha = "c61cbb396e2a8175d8b2da51f0fdac885a4ccd22c9f64dafa5aa2c455dc8a507" },
    @{ Folder = "vae"; Name = "ltx-2.3-22b-distilled_video_vae.safetensors"; Url = "$ltx/vae/ltx-2.3-22b-distilled_video_vae.safetensors"; Gb = 1.4; Sha = "e68d6d8f8a42942ac9b862cc315beb3bc30805a8876c7ad63ba5bf7a2b8e168a" },
    @{ Folder = "vae"; Name = "ltx-2.3-22b-distilled_audio_vae.safetensors"; Url = "$ltx/vae/ltx-2.3-22b-distilled_audio_vae.safetensors"; Gb = 0.3; Sha = "3cd6a6eb8cb28f5ecc12f1f3126952b2a3d2b0b42ad3270e63cefafafe0d9b57" }
)
foreach ($file in $videoFiles) { $file.Dir = $ModelsDir }

# Bildmodell (Bauplan Bild, gemessen in B0, siehe docs\11-Bild.md). Liest den Prompt mit Qwen3 4B.
$imageFiles = @(
    @{ Folder = "diffusion_models"; Name = "flux-2-klein-4b-Q8_0.gguf"; Url = "https://huggingface.co/unsloth/FLUX.2-klein-4B-GGUF/resolve/main/flux-2-klein-4b-Q8_0.gguf"; Gb = 4.0; Sha = "24a812e8f9b640e21c784164ea48571d8017ca22873696f4badeeabb006d509c" },
    @{ Folder = "text_encoders"; Name = "qwen_3_4b.safetensors"; Url = "https://huggingface.co/Comfy-Org/Z-Image-Turbo/resolve/main/split_files/text_encoders/qwen_3_4b.safetensors"; Gb = 7.5; Sha = "6c671498573ac2f7a5501502ccce8d2b08ea6ca2f661c458e708f36b36edfc5a" },
    @{ Folder = "vae"; Name = "flux2-vae.safetensors"; Url = "https://huggingface.co/Comfy-Org/Flux-2-Klein-4B/resolve/main/split_files/vae/flux2-vae.safetensors"; Gb = 0.3; Sha = "868fe7b343cc8f3a19dbcfcafbc3d5f888802be3f89bd81b65b3621a066ce8f3" }
)
foreach ($folder in @("diffusion_models", "text_encoders", "vae", "background_removal", "upscale_models", "checkpoints")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $ImageDir $folder) | Out-Null
}
foreach ($file in $imageFiles) { $file.Dir = $ImageDir }

# Musik (Bauplan Musik und Stimmen, gemessen in M-0): ACE-Step 1.5 Turbo (Apache 2.0) mit dem Planer Qwen 1.7B.
$acestep = "https://huggingface.co/Comfy-Org/ace_step_1.5_ComfyUI_files/resolve/main/split_files"
$musicFiles = @(
    @{ Folder = "diffusion_models"; Name = "acestep_v1.5_turbo.safetensors"; Url = "$acestep/diffusion_models/acestep_v1.5_turbo.safetensors"; Gb = 4.8; Sha = "3f6e0797fad420a39bd33979eb6e840e30989e34a3794e843d23b60ec6e422d7" },
    @{ Folder = "text_encoders"; Name = "qwen_0.6b_ace15.safetensors"; Url = "$acestep/text_encoders/qwen_0.6b_ace15.safetensors"; Gb = 1.2; Sha = "fd4590c82153b8ddb67e15a2e7aaa8afa8b83a858c8a9b82a4831063156aa7a7" },
    @{ Folder = "text_encoders"; Name = "qwen_1.7b_ace15.safetensors"; Url = "$acestep/text_encoders/qwen_1.7b_ace15.safetensors"; Gb = 3.7; Sha = "ed63e9247d1f55f3ace04fa11e95b085fc82d459c82c5626f0b2e37b91ebd710" },
    @{ Folder = "vae"; Name = "ace_1.5_vae.safetensors"; Url = "$acestep/vae/ace_1.5_vae.safetensors"; Gb = 0.3; Sha = "6de92e3a862acd287e08b024ac90f0783a8635451b728721a33ff03565bcb2bb" }
)
foreach ($folder in @("diffusion_models", "text_encoders", "vae")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $MusicDir $folder) | Out-Null
}
foreach ($file in $musicFiles) { $file.Dir = $MusicDir }

# N3 Bildbearbeitung: BiRefNet (MIT) und Real-ESRGAN (BSD-3-Clause).
$imageToolFiles = @(
    @{ Folder = "background_removal"; Name = "birefnet.safetensors"; Url = "https://huggingface.co/Comfy-Org/BiRefNet/resolve/main/background_removal/birefnet.safetensors"; Gb = 0.42; Sha = "9ab37426bf4de0567af6b5d21b16151357149139362e6e8992021b8ce356a154" },
    @{ Folder = "upscale_models"; Name = "RealESRGAN_x4.pth"; Url = "https://huggingface.co/ai-forever/Real-ESRGAN/resolve/main/RealESRGAN_x4.pth"; Gb = 0.07; Sha = "aa00f09ad753d88576b21ed977e97d634976377031b178acc3b5b238df463400" }
)
foreach ($file in $imageToolFiles) { $file.Dir = $ImageDir }

# 3D aus Bild: Hunyuan3D-2mini (Tencent Hunyuan Community License: nicht erlaubt in der EU, in Grossbritannien und in Suedkorea).
$model3dFiles = @(
    @{ Folder = "checkpoints"; Name = "hunyuan3d-dit-v2-mini.safetensors"; Url = "https://huggingface.co/tencent/Hunyuan3D-2mini/resolve/main/hunyuan3d-dit-v2-mini/model.fp16.safetensors"; Gb = 3.56; Sha = "3cc66f3bea33e4062b7dbc875ffe1d70c4888914aec3e91b60f94e9bd01b522b" }
)
$model3dMultiFiles = @(
    @{ Folder = "checkpoints"; Name = "hunyuan3d-dit-v2-mv.safetensors"; Url = "https://huggingface.co/tencent/Hunyuan3D-2mv/resolve/main/hunyuan3d-dit-v2-mv/model.fp16.safetensors"; Gb = 4.93; Sha = "d36f5881bcdc56726b73e517cd444c13c60732431622da7268145355c8d38e9c" }
)
foreach ($file in $model3dFiles + $model3dMultiFiles) { $file.Dir = $ImageDir }

$files = @()
if ($Models) {
    $files += $videoFiles
}
elseif ($Companions) {
    # Nur die Zusatzdateien: Das Videomodell selbst kommt z.B. von Hugging Face (Create-Hub).
    $files += @($videoFiles | Where-Object { $_.Folder -ne "diffusion_models" })
}
elseif (-not ($Images -or $ImageTools -or $Music -or $Model3D)) {
    $files += $videoFiles
}
if ($Images) { $files += $imageFiles }
if ($ImageTools) { $files += $imageToolFiles }
if ($Music) { $files += $musicFiles }
if ($Model3D) { $files += $model3dFiles }
if ($Model3DMulti) { $files += $model3dMultiFiles }
$missing = @($files | Where-Object { -not (Test-Path (Join-Path (Join-Path $_.Dir $_.Folder) $_.Name)) })

# Tencent-Lizenz (Hunyuan3D): vor dem Download einmal ausdrücklich bestätigen. Nicht erlaubt in der EU, in Grossbritannien und in Südkorea.
$tencent = @($missing | Where-Object { $_.Name -like "hunyuan3d-*" })
if ($tencent.Count -gt 0) {
    Write-Host ""
    Write-Host "  LIZENZ-HINWEIS: 3D aus Bild nutzt Hunyuan3D von Tencent." -ForegroundColor Yellow
    Write-Host "  Lizenz: Tencent Hunyuan Community License (https://huggingface.co/tencent/Hunyuan3D-2mini/blob/main/LICENSE)."
    Write-Host "  Die Nutzung ist in der EU, in Grossbritannien und in Südkorea NICHT erlaubt."
    Write-Host "  Laden und nutzen nur, wenn du ausserhalb dieser Gebiete bist (z.B. in der Schweiz) und die Lizenz akzeptierst."
    $accepted = $TencentLizenzOk
    if (-not $accepted) {
        if ([Environment]::UserInteractive -and -not [Console]::IsInputRedirected) {
            $answer = Read-Host "  Ich bin nicht in der EU, in Grossbritannien oder Südkorea und akzeptiere die Lizenz. Tippe JA zum Laden"
            $accepted = $answer.Trim() -ceq "JA"
        }
    }
    if (-not $accepted) {
        Write-Host "  Nicht bestätigt: Die 3D-Modelle werden nicht geladen." -ForegroundColor Yellow
        $missing = @($missing | Where-Object { $_.Name -notlike "hunyuan3d-*" })
    }
    else {
        Write-Host "  Bestätigt." -ForegroundColor Green
    }
    Write-Host ""
}

if ($ImageTools -and -not ($Models -or $Companions -or $Images -or $Music)) { Write-Host "4/5  Bildbearbeitung (BiRefNet und Real-ESRGAN) ..." }
elseif ($Music -and -not ($Models -or $Companions -or $Images -or $ImageTools)) { Write-Host "4/5  Musikmodell (ACE-Step 1.5 Turbo, Planer 1.7B, VAE) ..." }
elseif ($Images -and -not ($Models -or $Companions -or $Music -or $ImageTools)) { Write-Host "4/5  Bildmodell (FLUX.2 klein 4B, Qwen3 4B, VAE) ..." }
else { Write-Host "4/5  Gewählte Video-, Bild- und Musikmodelle ..." }
if ($missing.Count -eq 0) {
    Write-Host $(if ($tencent.Count -gt 0) { "  Nichts zu laden." } else { "  Alle Modelldateien sind da." })
}
elseif (-not $Models -and -not $Companions -and -not $Images -and -not $ImageTools -and -not $Music -and -not $Model3D) {
    $gb = ($missing | Measure-Object -Property Gb -Sum).Sum
    Write-Host ("  Es fehlen {0} Dateien (ca. {1:N1} GB). Laden mit: .\scripts\setup-video.ps1 -Models" -f $missing.Count, $gb)
}
else {
    $curl = Join-Path $env:SystemRoot "System32\curl.exe"
    foreach ($file in $missing) {
        $target = Join-Path (Join-Path $file.Dir $file.Folder) $file.Name
        $part = "$target.part"
        Write-Host ("  Lade {0} (ca. {1:N1} GB) ..." -f $file.Name, $file.Gb)
        $ErrorActionPreference = "Continue"
        & $curl -L --fail --retry 5 -C - -o $part $file.Url
        $ErrorActionPreference = "Stop"
        if ($LASTEXITCODE -ne 0) { throw "Download von $($file.Name) ist fehlgeschlagen. Nochmals starten, dann geht es weiter." }
        Write-Host "  Prüfe die Prüfsumme ..."
        $hash = (Get-FileHash $part -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne $file.Sha) {
            Remove-Item $part -Force
            throw "Prüfsumme von $($file.Name) stimmt nicht. Die Datei wurde gelöscht. Nochmals starten."
        }
        Move-Item $part $target -Force
    }
}

# ---------------------------------------------------------------- 5. Prüfen

Write-Host "5/5  Prüfe PyTorch und die Grafikkarte ..."
$python = Join-Path $ComfyDir ".venv\Scripts\python.exe"
& $python -s -c "import torch; ok = torch.cuda.is_available(); print('  PyTorch', torch.__version__, '| Grafikkarte:', torch.cuda.get_device_name(0) if ok else 'nicht gefunden'); raise SystemExit(0 if ok else 1)"
if ($LASTEXITCODE -ne 0) { throw "PyTorch findet keine Grafikkarte (siehe oben)." }
Write-Host ""
Write-Host "Fertig. Testen: engines\comfyui\.venv\Scripts\python.exe -s python\video\v0_test.py --label test --extra=--cache-none"
