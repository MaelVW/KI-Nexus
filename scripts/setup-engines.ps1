<#
.SYNOPSIS
    Lädt den passenden llama.cpp-Build nach engines\llama.cpp\: CUDA (NVIDIA), Vulkan (AMD, Intel) oder CPU.

.DESCRIPTION
    Das Skript holt die ZIP-Dateien vom offiziellen GitHub-Release von llama.cpp:
    die Programme (llama-server.exe usw.) und bei CUDA die CUDA-Laufzeit-DLLs.
    Es prüft die SHA-256-Prüfsummen, entpackt alles und schreibt engines\llama.cpp\version.json
    (Version, Build-Art und die Liste der Modell-Architekturen, die dieser Build kennt).
    Nichts wird systemweit installiert. Den Ordner engines\ kann man jederzeit löschen und neu aufbauen.

    Welcher Build (bei -Backend auto), gleiche Regeln wie in der App (HardwareInfo.RecommendedBackend):
    - NVIDIA mit Treiber für CUDA 13: CUDA 13.4. Treiber nur für CUDA 12.4 bis 12.x: CUDA 12.4. Älter: Vulkan.
    - AMD oder Intel: Vulkan.
    - Keine Grafikkarte: CPU.
    - Windows auf ARM (z.B. Snapdragon): Vulkan oder CPU, Builds für arm64.

.PARAMETER Version
    Build von llama.cpp, z.B. "b11960". Mit "latest" nimmt das Skript das neueste stabile Release.

.PARAMETER Backend
    auto (Standard), cuda, vulkan oder cpu.

.PARAMETER Cuda
    CUDA-Version bei -Backend cuda: "13.4" (Standard, mit Code für RTX 50) oder "12.4".

.PARAMETER Force
    Neu herunterladen, auch wenn diese Version schon installiert ist.

.PARAMETER OnlyArchitectures
    Nichts laden, nur die Liste der Architekturen in version.json nachtragen (für ältere Installationen).

.PARAMETER NoPopup
    Bei einem Fehler keine Windows-Meldung, nur Text. Fehlercodes KN-300 bis KN-303: docs\13-Fehlercodes.md.

.EXAMPLE
    .\scripts\setup-engines.ps1
    .\scripts\setup-engines.ps1 -Backend vulkan -Force
    .\scripts\setup-engines.ps1 -Version latest
#>
param(
    [string]$Version = "b11960",
    [ValidateSet("auto", "cuda", "vulkan", "cpu")]
    [string]$Backend = "auto",
    [ValidateSet("", "13.4", "12.4")]
    [string]$Cuda = "",
    [switch]$Force,
    [switch]$OnlyArchitectures,
    [switch]$NoPopup
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "lib\fehlercodes.ps1")
if ($NoPopup) { $script:KnNoPopup = $true }
# Jeder Fehler ohne eigenen Code gilt als fehlgeschlagener Download (KN-300).
trap { Stop-KnFromError $_ "KN-300" }
# Windows PowerShell 5.1 nutzt sonst manchmal altes TLS, das GitHub ablehnt.
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Net.Http

$Repo = "ggml-org/llama.cpp"
$Root = Split-Path -Parent $PSScriptRoot
$EnginesDir = Join-Path $Root "engines"
$TargetDir = Join-Path $EnginesDir "llama.cpp"
$DownloadDir = Join-Path $EnginesDir "downloads"
$VersionFile = Join-Path $TargetDir "version.json"
$Headers = @{ "User-Agent" = "KI-Nexus-Setup"; "Accept" = "application/vnd.github+json" }

function Get-Release([string]$Tag) {
    Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/tags/$Tag" -Headers $Headers
}

# "latest" zeigt bei llama.cpp auf ein Release, das nur den Namen des passenden Builds enthält.
function Resolve-Version([string]$Requested) {
    if ($Requested -ne "latest") { return $Requested }
    $latest = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/latest" -Headers $Headers
    $tagAsset = $latest.assets | Where-Object { $_.name -eq "nightly-tag.txt" } | Select-Object -First 1
    if (-not $tagAsset) { return $latest.tag_name }
    $client = New-Object System.Net.Http.HttpClient
    try { return $client.GetStringAsync($tagAsset.browser_download_url).Result.Trim() } finally { $client.Dispose() }
}

function Save-WithProgress([string]$Url, [string]$OutFile, [long]$TotalBytes) {
    $client = New-Object System.Net.Http.HttpClient
    $client.Timeout = [TimeSpan]::FromMinutes(30)
    try {
        $response = $client.GetAsync($Url, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).Result
        $response.EnsureSuccessStatusCode() | Out-Null
        $source = $response.Content.ReadAsStreamAsync().Result
        $output = [IO.File]::Create($OutFile)
        try {
            $buffer = New-Object byte[] (1MB)
            $done = 0L
            $nextReport = 10
            while (($read = $source.Read($buffer, 0, $buffer.Length)) -gt 0) {
                $output.Write($buffer, 0, $read)
                $done += $read
                $percent = [int](100 * $done / [Math]::Max(1, $TotalBytes))
                if ($percent -ge $nextReport) {
                    Write-Host ("    {0,3} %  ({1:N0} von {2:N0} MB)" -f $percent, ($done / 1MB), ($TotalBytes / 1MB))
                    $nextReport += 10
                }
            }
        }
        finally { $output.Dispose(); $source.Dispose() }
    }
    finally { $client.Dispose() }
}

function Assert-Checksum([string]$File, $Asset) {
    if (-not $Asset.digest) {
        Write-Warning "GitHub nennt keine Prüfsumme für $($Asset.name). Die Datei wird ohne Prüfung verwendet."
        return
    }
    $expected = ($Asset.digest -replace "^sha256:", "").ToUpperInvariant()
    $actual = (Get-FileHash -Path $File -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($expected -ne $actual) {
        Remove-Item $File -Force
        throw "[KN-301] Prüfsumme falsch für $($Asset.name). Erwartet $expected, erhalten $actual. Datei gelöscht."
    }
    Write-Host "    Prüfsumme stimmt (SHA-256)."
}

# ---------------------------------------------------------------- Passender Build

<#
    Liefert @{ Backend = "cuda"|"vulkan"|"cpu"; Cuda = "13.4"|"12.4"|$null; Arch = "x64"|"arm64"; Reason = "..." }.
#>
function Get-RecommendedBuild {
    $arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64" -or $env:PROCESSOR_ARCHITEW6432 -eq "ARM64") { "arm64" } else { "x64" }
    $vendors = @()
    try {
        $vendors = @(Get-CimInstance Win32_VideoController -ErrorAction Stop | ForEach-Object {
            if ($_.PNPDeviceID -match "VEN_([0-9A-Fa-f]{4})") {
                switch ($Matches[1].ToUpperInvariant()) { "10DE" { "nvidia" } "1002" { "amd" } "1022" { "amd" } "8086" { "intel" } default { "other" } }
            }
        })
    }
    catch { }

    if ($vendors -contains "nvidia") {
        $cudaVersion = $null
        $smi = Get-Command nvidia-smi -ErrorAction SilentlyContinue
        if ($smi) {
            $text = (& $smi.Source 2>$null) -join "`n"
            if ($text -match "CUDA Version:\s*(\d+)\.(\d+)") { $cudaVersion = [version]"$($Matches[1]).$($Matches[2])" }
        }
        if ($arch -eq "arm64") { return @{ Backend = "vulkan"; Cuda = $null; Arch = $arch; Reason = "NVIDIA auf ARM: Vulkan" } }
        if (-not $cudaVersion -or $cudaVersion -ge [version]"13.0") { return @{ Backend = "cuda"; Cuda = "13.4"; Arch = $arch; Reason = "NVIDIA, Treiber kann CUDA $cudaVersion" } }
        if ($cudaVersion -ge [version]"12.4") { return @{ Backend = "cuda"; Cuda = "12.4"; Arch = $arch; Reason = "NVIDIA, Treiber kann nur CUDA $cudaVersion" } }
        return @{ Backend = "vulkan"; Cuda = $null; Arch = $arch; Reason = "NVIDIA-Treiber zu alt für CUDA (kann $cudaVersion), darum Vulkan" }
    }
    if ($vendors -contains "amd" -or $vendors -contains "intel") {
        $names = ($vendors | Where-Object { $_ -eq "amd" -or $_ -eq "intel" } | Select-Object -Unique) -join " und "
        return @{ Backend = "vulkan"; Cuda = $null; Arch = $arch; Reason = "Grafikkarte von $names" }
    }
    return @{ Backend = "cpu"; Cuda = $null; Arch = $arch; Reason = "keine passende Grafikkarte gefunden" }
}

# Die Architektur-Namen ("llama", "qwen3", ...) stehen im Quellcode genau dieser Version in src\llama-arch.cpp.
function Get-Architectures([string]$Tag) {
    try {
        $client = New-Object System.Net.Http.HttpClient
        try { $source = $client.GetStringAsync("https://raw.githubusercontent.com/$Repo/$Tag/src/llama-arch.cpp").Result } finally { $client.Dispose() }
        $names = [regex]::Matches($source, '\{\s*LLM_ARCH_[A-Z0-9_]+\s*,\s*"([^"]+)"\s*\}') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique
        return @($names | Where-Object { $_ -ne "clip" -and $_ -ne "(unknown)" })
    }
    catch {
        Write-Warning "Liste der Architekturen nicht geladen ($($_.Exception.Message)). KI-Nexus prüft dann nur die Grösse."
        return @()
    }
}

function Write-VersionFile([string]$Dir, [hashtable]$Data) {
    $Data | ConvertTo-Json -Depth 3 | Set-Content -Path (Join-Path $Dir "version.json") -Encoding UTF8
}

# ---------------------------------------------------------------- Ablauf

$Version = Resolve-Version $Version

if ($OnlyArchitectures) {
    if (-not (Test-Path $VersionFile)) { throw "[KN-300] llama.cpp ist noch nicht eingerichtet." }
    $installed = Get-Content $VersionFile -Raw | ConvertFrom-Json
    $data = @{}
    $installed.PSObject.Properties | ForEach-Object { $data[$_.Name] = $_.Value }
    if (-not $data.ContainsKey("backend")) { $data["backend"] = if ($data["cuda"]) { "cuda" } else { "cpu" } }
    $data["architectures"] = Get-Architectures $installed.version
    Write-VersionFile $TargetDir $data
    Write-Host "Architekturen nachgetragen: $($data['architectures'].Count)"
    exit 0
}

$build = Get-RecommendedBuild
if ($Backend -ne "auto") {
    $build.Backend = $Backend
    $build.Reason = "von Hand gewählt"
    $build.Cuda = if ($Backend -eq "cuda") { if ($Cuda) { $Cuda } else { "13.4" } } else { $null }
}
elseif ($Cuda -and $build.Backend -eq "cuda") { $build.Cuda = $Cuda }

$label = if ($build.Backend -eq "cuda") { "CUDA $($build.Cuda)" } else { $build.Backend }
Write-Host "llama.cpp $Version, Build: $label ($($build.Arch)) - $($build.Reason)"

if ((Test-Path $VersionFile) -and -not $Force) {
    $installed = Get-Content $VersionFile -Raw | ConvertFrom-Json
    $installedBackend = if ($installed.backend) { $installed.backend } elseif ($installed.cuda) { "cuda" } else { "cpu" }
    $installedCuda = if ($installedBackend -eq "cuda") { $installed.cuda } else { $null }
    if ($installed.version -eq $Version -and $installedBackend -eq $build.Backend -and $installedCuda -eq $build.Cuda) {
        Write-Host "Ist schon installiert in $TargetDir. Nichts zu tun. (Mit -Force neu laden.)"
        exit 0
    }
}

$release = Get-Release $Version
$wanted = switch ($build.Backend) {
    "cuda" { @("llama-$Version-bin-win-cuda-$($build.Cuda)-$($build.Arch).zip", "cudart-llama-bin-win-cuda-$($build.Cuda)-$($build.Arch).zip") }
    "vulkan" { @("llama-$Version-bin-win-vulkan-$($build.Arch).zip") }
    default { @("llama-$Version-bin-win-cpu-$($build.Arch).zip") }
}
New-Item -ItemType Directory -Force -Path $DownloadDir | Out-Null

$zipFiles = @()
foreach ($name in $wanted) {
    $asset = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if (-not $asset) { throw "[KN-303] Datei $name fehlt im Release $Version. Für diesen Laptop gibt es dort keinen passenden Build." }

    $zip = Join-Path $DownloadDir $name
    Write-Host ("Lade {0} ({1:N0} MB) ..." -f $name, ($asset.size / 1MB))
    Save-WithProgress -Url $asset.browser_download_url -OutFile $zip -TotalBytes $asset.size
    Assert-Checksum -File $zip -Asset $asset
    $zipFiles += $zip
}

# Erst in einen neuen Ordner entpacken, dann austauschen. So bleibt die alte Version heil, falls etwas schiefgeht.
$staging = "$TargetDir.neu"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Path $staging | Out-Null
foreach ($zip in $zipFiles) {
    Write-Host "Entpacke $(Split-Path $zip -Leaf) ..."
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $staging)
}

if (-not (Test-Path (Join-Path $staging "llama-server.exe"))) {
    throw "[KN-302] llama-server.exe fehlt nach dem Entpacken. Der Aufbau des Releases hat sich wohl geändert."
}

Write-Host "Lade die Liste der Modell-Architekturen ..."
Write-VersionFile $staging @{
    version       = $Version
    backend       = $build.Backend
    cuda          = $build.Cuda
    arch          = $build.Arch
    reason        = $build.Reason
    architectures = Get-Architectures $Version
    source        = "https://github.com/$Repo/releases/tag/$Version"
    installedAt   = (Get-Date).ToString("o")
}

if (Test-Path $TargetDir) { Remove-Item $TargetDir -Recurse -Force }
Rename-Item -Path $staging -NewName (Split-Path $TargetDir -Leaf)
Remove-Item $DownloadDir -Recurse -Force

Write-Host ""
Write-Host "Fertig: $TargetDir"
& (Join-Path $TargetDir "llama-server.exe") --version
if ($LASTEXITCODE -ne 0) {
    throw "[KN-302] llama-server.exe --version endet mit Code $LASTEXITCODE. Oft fehlt die Microsoft Visual C++ Runtime (winget install Microsoft.VCRedist.2015+.x64)."
}
exit 0
