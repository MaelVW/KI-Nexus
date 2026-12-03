<#
.SYNOPSIS
    Fehlercodes für Installation und Einrichtung (KN-xxx), Windows-Meldung, Log und gemeinsame Helfer.

.DESCRIPTION
    Wird von den Setup-Skripten eingebunden ( . "$PSScriptRoot\lib\fehlercodes.ps1" ). Allein ausführen bringt nichts.
    Jeder Fehler zeigt eine Windows-Meldung "Fehlercode KN-xxx", schreibt in data\logs\installation.log
    und beendet das Skript mit Exit-Code xxx (die Zahl aus dem Fehlercode).
    Die Liste aller Codes mit Lösung: docs\13-Fehlercodes.md (auf GitHub verlinkt).

    Keine Meldung (z.B. wenn ein KI-Assistent installiert): Schalter -NoPopup des Skripts
    oder Umgebungsvariable KINEXUS_NOPOPUP=1.

    install.ps1 hat eine eigene kleine Kopie von Show-KnError, weil es mit "irm | iex" ohne diese Datei läuft.
#>

# Get-FileHash fehlt, wenn Windows PowerShell den Modulpfad von PowerShell 7 erbt (z.B. aus einem pwsh-Fenster gestartet).
# Dann zuerst das Modul aus dem Windows-Ordner laden, sonst selbst rechnen (.NET).
if (-not (Get-Command Get-FileHash -ErrorAction SilentlyContinue)) {
    $utility = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1'
    try { Import-Module $utility -ErrorAction Stop } catch { }
}
if (-not (Get-Command Get-FileHash -ErrorAction SilentlyContinue)) {
    function Get-FileHash {
        param([Parameter(Mandatory, Position = 0)][Alias('LiteralPath')][string]$Path, [string]$Algorithm = 'SHA256')
        $stream = [System.IO.File]::OpenRead((Resolve-Path -LiteralPath $Path).ProviderPath)
        try {
            $hasher = [System.Security.Cryptography.HashAlgorithm]::Create($Algorithm)
            $bytes = $hasher.ComputeHash($stream)
            [pscustomobject]@{ Algorithm = $Algorithm; Hash = ([BitConverter]::ToString($bytes) -replace '-', ''); Path = $Path }
        } finally { $stream.Dispose() }
    }
}

$script:KnWikiUrl = "https://github.com/MaelVW/KI-Nexus/blob/main/docs/13-Fehlercodes.md"
$script:KnRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$script:KnNoPopup = ($env:KINEXUS_NOPOPUP -eq "1")

# Kurztitel pro Code. Die Lösung steht in docs\13-Fehlercodes.md.
$script:KnCodes = [ordered]@{
    "KN-100" = ".NET ist nicht installiert"
    "KN-101" = "Das .NET 10 SDK fehlt"
    "KN-102" = "Die App liess sich nicht bauen"
    "KN-104" = "Zu wenig Speicherplatz"
    "KN-200" = "GitHub ist nicht erreichbar"
    "KN-201" = "Download von KI-Nexus fehlgeschlagen"
    "KN-202" = "Die heruntergeladene Datei ist kein KI-Nexus"
    "KN-203" = "Dateien liessen sich nicht kopieren"
    "KN-204" = "KI-Nexus läuft noch"
    "KN-300" = "Download von llama.cpp fehlgeschlagen"
    "KN-301" = "Prüfsumme von llama.cpp falsch"
    "KN-302" = "llama.cpp startet nicht"
    "KN-303" = "Kein passender llama.cpp-Build"
    "KN-310" = "Keine passende Grafikkarte gefunden"
    "KN-400" = "uv (Python) liess sich nicht installieren"
    "KN-500" = "Einrichtung der Sprache fehlgeschlagen"
    "KN-510" = "Einrichtung des Trainings fehlgeschlagen"
    "KN-520" = "Einrichtung von Video/Bild fehlgeschlagen"
    "KN-530" = "Einrichtung der Stimmen fehlgeschlagen"
    "KN-540" = "Einrichtung von Wissen fehlgeschlagen"
    "KN-550" = "Einrichtung von Code ausführen fehlgeschlagen"
    "KN-900" = "Unerwarteter Fehler"
}

function Write-KnLog([string]$Text) {
    try {
        $dir = Join-Path $script:KnRoot "data\logs"
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $line = "{0:yyyy-MM-dd HH:mm:ss}  {1}" -f (Get-Date), $Text
        [IO.File]::AppendAllText((Join-Path $dir "installation.log"), $line + [Environment]::NewLine, [Text.Encoding]::UTF8)
    }
    catch { }
}

function Get-KnTitle([string]$Code) {
    if ($script:KnCodes.Contains($Code)) { return $script:KnCodes[$Code] }
    return "Fehler"
}

<#
    Zeigt "Fehlercode KN-xxx ist fehlgeschlagen" als Windows-Meldung (vorne, mit Knopf zur Hilfe-Seite).
    -Warning: nur ein Hinweis (gelbes Symbol), das Skript läuft weiter.
#>
function Show-KnError([string]$Code, [string]$Detail = "", [switch]$Warning) {
    $title = Get-KnTitle $Code
    $kind = if ($Warning) { "HINWEIS" } else { "FEHLER" }
    Write-Host ""
    Write-Host "$kind $Code - $title" -ForegroundColor $(if ($Warning) { "Yellow" } else { "Red" })
    if ($Detail) { Write-Host "  $Detail" }
    Write-Host "  Hilfe: $($script:KnWikiUrl)#$($Code.ToLowerInvariant())"
    Write-KnLog "$kind $Code $title. $Detail"

    if ($script:KnNoPopup) { return }
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $text = "Fehlercode $Code ist fehlgeschlagen:`n$title`n`n"
        if ($Warning) { $text = "Hinweis $Code`n$title`n`n" }
        if ($Detail) { $text += "$Detail`n`n" }
        $text += "Im Wiki unter $Code steht, was fehlt und wie du es behebst.`nHilfe-Seite jetzt öffnen?"
        $owner = New-Object System.Windows.Forms.Form -Property @{ TopMost = $true; ShowInTaskbar = $false }
        $icon = if ($Warning) { [System.Windows.Forms.MessageBoxIcon]::Warning } else { [System.Windows.Forms.MessageBoxIcon]::Error }
        $answer = [System.Windows.Forms.MessageBox]::Show($owner, $text, "KI-Nexus - $Code", [System.Windows.Forms.MessageBoxButtons]::YesNo, $icon)
        $owner.Dispose()
        if ($answer -eq [System.Windows.Forms.DialogResult]::Yes) { Start-Process "$($script:KnWikiUrl)#$($Code.ToLowerInvariant())" }
    }
    catch { }
}

# Meldung zeigen und das Skript mit Exit-Code = Nummer des Fehlercodes beenden.
function Stop-KnError([string]$Code, [string]$Detail = "") {
    Show-KnError -Code $Code -Detail $Detail
    exit ([int]($Code -replace "\D", ""))
}

<#
    Für throw in den Skripten: "[KN-301] Text" setzt den Code. Der trap oben im Skript ruft dann
    Stop-KnFromError mit dem Standard-Code des Skripts auf.
#>
function Stop-KnFromError($ErrorRecord, [string]$DefaultCode) {
    $message = $ErrorRecord.Exception.Message
    $code = $DefaultCode
    if ($message -match "^\[(KN-\d{3})\]\s*(.*)$") { $code = $Matches[1]; $message = $Matches[2] }
    Stop-KnError -Code $code -Detail $message
}

<#
    Prüft das .NET SDK. Gibt die höchste SDK-Version zurück, sonst Abbruch mit KN-100 / KN-101.
    Gebaut wird net10.0. Ein neueres SDK (z.B. 11) baut das auch.
#>
function Assert-KnDotnet {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Stop-KnError "KN-100" "Installiere das .NET 10 SDK (winget install Microsoft.DotNet.SDK.10) und starte KI-Nexus dann nochmals."
    }
    $sdks = @(& dotnet --list-sdks 2>$null | ForEach-Object { ($_ -split " ")[0] } | Where-Object { $_ -match "^\d+\." })
    $ok = $sdks | Where-Object { [int]($_.Split(".")[0]) -ge 10 } | Sort-Object { [version]($_ -replace "-.*$", "") } | Select-Object -Last 1
    if (-not $ok) {
        $found = if ($sdks) { "Gefunden: SDK $($sdks -join ', ')." } else { "Gefunden: nur die .NET-Laufzeit, kein SDK." }
        Stop-KnError "KN-101" "$found Nötig ist das .NET 10 SDK (winget install Microsoft.DotNet.SDK.10)."
    }
    return $ok
}

# Freier Platz auf dem Laufwerk von KI-Nexus. Zu wenig = KN-104.
function Assert-KnFreeSpace([string]$Path, [int]$NeededGb) {
    try {
        $drive = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Path))
        $free = (New-Object IO.DriveInfo $drive).AvailableFreeSpace / 1GB
        if ($free -lt $NeededGb) {
            Stop-KnError "KN-104" ("Auf {0} sind nur noch {1:N1} GB frei, nötig sind mindestens {2} GB." -f $drive, $free, $NeededGb)
        }
    }
    catch { }
}

<#
    Sucht uv. Fehlt es, lädt es die feste, getestete Version von GitHub (astral-sh/uv) mit Prüfsumme
    nach %USERPROFILE%\.local\bin (wie der offizielle Installer) und trägt den Ordner in den PATH ein.
    Fehler = KN-400.
#>
function Install-KnUv([string]$Version = "0.11.26") {
    $bin = Join-Path $env:USERPROFILE ".local\bin"
    if (Get-Command uv -ErrorAction SilentlyContinue) { return }
    if (Test-Path (Join-Path $bin "uv.exe")) {
        $env:Path = "$bin;$env:Path"
        return
    }

    Write-Host "uv (Python-Werkzeug) fehlt, lade uv $Version ..."
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $headers = @{ "User-Agent" = "KI-Nexus-Setup"; "Accept" = "application/vnd.github+json" }
        $release = Invoke-RestMethod -Uri "https://api.github.com/repos/astral-sh/uv/releases/tags/$Version" -Headers $headers
        $asset = $release.assets | Where-Object { $_.name -eq "uv-x86_64-pc-windows-msvc.zip" } | Select-Object -First 1
        if (-not $asset) { throw "Datei uv-x86_64-pc-windows-msvc.zip fehlt im Release $Version." }

        $temp = Join-Path $env:TEMP "kinexus-uv-$([Guid]::NewGuid().ToString('N'))"
        New-Item -ItemType Directory -Path $temp | Out-Null
        try {
            $zip = Join-Path $temp $asset.name
            Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zip -UseBasicParsing
            if ($asset.digest) {
                $expected = ($asset.digest -replace "^sha256:", "").ToUpperInvariant()
                if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $expected) { throw "Prüfsumme von uv stimmt nicht." }
            }
            Expand-Archive -Path $zip -DestinationPath (Join-Path $temp "x")
            New-Item -ItemType Directory -Force -Path $bin | Out-Null
            Get-ChildItem (Join-Path $temp "x") -Recurse -Filter "*.exe" | Copy-Item -Destination $bin -Force
        }
        finally { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }

        $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
        if (-not (($userPath -split ";") -contains $bin)) {
            [Environment]::SetEnvironmentVariable("Path", (($userPath.TrimEnd(";"), $bin) -join ";").TrimStart(";"), "User")
        }
        $env:Path = "$bin;$env:Path"
        if (-not (Test-Path (Join-Path $bin "uv.exe"))) { throw "uv.exe fehlt nach dem Entpacken." }
        Write-Host "  uv ist installiert in $bin"
        Write-KnLog "uv $Version installiert nach $bin"
    }
    catch {
        Stop-KnError "KN-400" $_.Exception.Message
    }
}
