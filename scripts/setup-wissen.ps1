<#
.SYNOPSIS
    Richtet das Tool Wissen ein: Embedding- und Reranker-Modell (Qwen3, Apache 2.0) für die Suche in eigenen Dokumenten.

.DESCRIPTION
    Lädt zwei Modelle von Hugging Face nach models\wissen (zusammen ca. 1.3 GB) und prüft die Prüfsummen:
    - Qwen3-Embedding-0.6B (Q8_0): macht aus Text Vektoren für die Suche.
    - Qwen3-Reranker-0.6B (Q8_0): bewertet die Treffer neu (genauer). Ohne ihn geht die Suche auch.
    Beide laufen über das vorhandene llama.cpp, keine Python-Umgebung nötig.
    Ist eine Datei schon da und stimmt die Prüfsumme, wird sie nicht neu geladen.

.EXAMPLE
    .\scripts\setup-wissen.ps1
#>
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "lib\fehlercodes.ps1")
# Fehler zeigen eine Windows-Meldung mit Code (Liste: docs\13-Fehlercodes.md).
trap { Stop-KnFromError $_ "KN-540" }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Root = Split-Path -Parent $PSScriptRoot
$ModelDir = Join-Path $Root "models\wissen"
New-Item -ItemType Directory -Force $ModelDir | Out-Null
Assert-KnFreeSpace $ModelDir 2

$Models = @(
    @{
        Name   = "Qwen3-Embedding-0.6B-Q8_0.gguf"
        Url    = "https://huggingface.co/Qwen/Qwen3-Embedding-0.6B-GGUF/resolve/main/Qwen3-Embedding-0.6B-Q8_0.gguf"
        Sha256 = "06507c7b42688469c4e7298b0a1e16deff06caf291cf0a5b278c308249c3e439"
    },
    @{
        Name   = "qwen3-reranker-0.6b-q8_0.gguf"
        Url    = "https://huggingface.co/ggml-org/Qwen3-Reranker-0.6B-Q8_0-GGUF/resolve/main/qwen3-reranker-0.6b-q8_0.gguf"
        Sha256 = "22c9979ce4fbcdc5acdc310c6641c32797eff1aa980b8f7a2db8a8ea23429a48"
    }
)

$i = 0
foreach ($model in $Models) {
    $i++
    $target = Join-Path $ModelDir $model.Name
    if ((Test-Path $target) -and (Get-FileHash $target -Algorithm SHA256).Hash -eq $model.Sha256) {
        Write-Host "$i/$($Models.Count)  $($model.Name) ist schon da."
        continue
    }

    Write-Host "$i/$($Models.Count)  Lade $($model.Name) (ca. 640 MB) ..."
    $partial = "$target.part"
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            $ProgressPreference = "SilentlyContinue"
            Invoke-WebRequest -Uri $model.Url -OutFile $partial -UseBasicParsing
            break
        }
        catch {
            Write-Host "  Versuch $attempt fehlgeschlagen: $($_.Exception.Message)"
            if ($attempt -eq 3) { throw "Das Modell konnte nicht geladen werden (Internet?). Nochmals starten." }
            Start-Sleep -Seconds 5
        }
    }

    if ((Get-FileHash $partial -Algorithm SHA256).Hash -ne $model.Sha256) {
        Remove-Item $partial -Force
        throw "Prüfsumme von $($model.Name) stimmt nicht. Nochmals starten."
    }

    Move-Item $partial $target -Force
}

Write-Host ""
Write-Host "Fertig. In KI-Nexus: Einstellungen -> Tools -> Wissen: Ordner hinzufügen, dann im Chat das Tool Wissen einschalten."
