<#
    Nur ASCII und ohne BOM: So geht die Datei mit "irm | iex" (als Text) und mit "powershell -File" (Windows PowerShell 5.1).

.SYNOPSIS
    Installiert KI-Nexus oder bringt es auf die neueste freigegebene Version (GitHub Release).

.DESCRIPTION
    Neu installieren (ein Befehl in PowerShell):
        irm https://raw.githubusercontent.com/MaelVW/KI-Nexus/main/scripts/install.ps1 | iex

    Aktualisieren: In KI-Nexus unter Einstellungen > Updates auf "Jetzt aktualisieren" klicken
    (startet dieses Skript), oder von Hand:
        .\scripts\install.ps1

    Was das Skript macht:
    1. Fragt GitHub nach dem neuesten Release (nur diese eine Anfrage und der Download, keine Daten von dir).
    2. Laedt den Quellcode dieses Releases als ZIP und packt ihn aus.
    3. Ersetzt die Programmteile (src, tests, docs, scripts, python ohne .venv, Dateien im Hauptordner).
       Deine Daten bleiben: data\ (Chats, Einstellungen, Galerie), models\, engines\, die Python-Umgebungen
       und deine KIs in kis\ (neue Beispiel-KIs kommen dazu, bestehende werden nie ueberschrieben).
    4. Legt bei einer neuen Installation die Verknuepfung "KI-Nexus" auf dem Desktop an.
    5. Richtet llama.cpp und uv ein (scripts\einrichten.ps1) und startet Start-KI-Nexus.bat: Es baut die App und startet sie.
    Liegt der Ordner nicht auf dem Windows-Laufwerk, kommen die Caches von uv und NuGet daneben (Ordner KI-Nexus-Cache).

    Selbst installieren muss man nur das .NET 10 SDK. Fehlt es oder geht etwas schief, zeigt eine
    Windows-Meldung den Fehlercode (KN-xxx). Liste mit Loesungen: docs/13-Fehlercodes.md.

    Ein Entwickler-Ordner (mit .git) wird nicht angefasst. Dort aktualisiert man mit "git pull".

.PARAMETER Path
    Wohin KI-Nexus kommt. Standard: %USERPROFILE%\KI-Nexus. Beim Update der Ordner der App.
    Andere Festplatte (ohne Parameter geht "irm | iex" nicht):
    & ([scriptblock]::Create((irm https://raw.githubusercontent.com/MaelVW/KI-Nexus/main/scripts/install.ps1))) -Path "D:\KI-Nexus"
.PARAMETER Tag
    Eine bestimmte Version, z.B. v1.12.0. Standard: die neueste.
.PARAMETER WaitForPid
    Vom Update-Knopf: Auf das Ende dieser KI-Nexus-Instanz warten, bevor Dateien ersetzt werden.
.PARAMETER NoStart
    Danach nicht bauen und starten.
.PARAMETER Force
    Auch installieren, wenn die Version schon dieselbe ist.
.PARAMETER FromZip
    Fuer Tests: statt von GitHub diese ZIP nehmen (gleicher Aufbau wie das ZIP eines Releases, z.B. von "git archive").
.PARAMETER NoPopup
    Keine Windows-Meldungen, nur Text (fuer KI-Assistenten und Skripte). Gleich wie KINEXUS_NOPOPUP=1.
#>
param(
    [string]$Path = (Join-Path $env:USERPROFILE "KI-Nexus"),
    [string]$Tag = "",
    [int]$WaitForPid = 0,
    [switch]$NoStart,
    [switch]$Force,
    [string]$FromZip = "",
    [switch]$NoPopup
)
$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# ---------------------------------------------------------------- Fehlercodes
# Jeder Fehler zeigt eine Windows-Meldung "Fehlercode KN-xxx" mit Link zur Hilfe (docs/13-Fehlercodes.md).
# Kopie aus scripts\lib\fehlercodes.ps1, weil dieses Skript mit "irm | iex" allein laeuft.
# -NoPopup oder KINEXUS_NOPOPUP=1: nur Text (fuer KI-Assistenten). Als Datei gestartet: Exit-Code = Nummer des Codes.

$KnWikiUrl = "https://github.com/MaelVW/KI-Nexus/blob/main/docs/13-Fehlercodes.md"
$KnNoPopup = $NoPopup -or ($env:KINEXUS_NOPOPUP -eq "1")
$KnTitles = @{
    "KN-100" = ".NET ist nicht installiert"
    "KN-101" = "Das .NET 10 SDK fehlt"
    "KN-104" = "Zu wenig Speicherplatz"
    "KN-200" = "GitHub ist nicht erreichbar"
    "KN-201" = "Download von KI-Nexus fehlgeschlagen"
    "KN-202" = "Die heruntergeladene Datei ist kein KI-Nexus"
    "KN-203" = "Dateien liessen sich nicht kopieren"
    "KN-204" = "KI-Nexus laeuft noch"
    "KN-900" = "Unerwarteter Fehler"
}

function Stop-KnInstall([string]$Code, [string]$Detail) {
    $title = $KnTitles[$Code]
    $help = "$KnWikiUrl#$($Code.ToLowerInvariant())"
    Write-Host ""
    Write-Host "FEHLER $Code - $title" -ForegroundColor Red
    if ($Detail) { Write-Host "  $Detail" }
    Write-Host "  Hilfe: $help"
    # Ins Log, wenn es den Ordner schon gibt (beim Update immer, bei einer Neuinstallation erst spaeter).
    if (Test-Path $Path) {
        try {
            $logDir = Join-Path $Path "data\logs"
            New-Item -ItemType Directory -Force -Path $logDir | Out-Null
            $line = "{0:yyyy-MM-dd HH:mm:ss}  FEHLER {1} {2}. {3}" -f (Get-Date), $Code, $title, $Detail
            [IO.File]::AppendAllText((Join-Path $logDir "installation.log"), $line + [Environment]::NewLine, [Text.Encoding]::UTF8)
        }
        catch { }
    }
    if (-not $KnNoPopup) {
        try {
            Add-Type -AssemblyName System.Windows.Forms
            $text = "Fehlercode $Code ist fehlgeschlagen:`n$title`n`n"
            if ($Detail) { $text += "$Detail`n`n" }
            $text += "Im Wiki unter $Code steht, was fehlt und wie du es behebst.`nHilfe-Seite jetzt oeffnen?"
            $owner = New-Object System.Windows.Forms.Form -Property @{ TopMost = $true; ShowInTaskbar = $false }
            $answer = [System.Windows.Forms.MessageBox]::Show($owner, $text, "KI-Nexus - $Code", "YesNo", "Error")
            $owner.Dispose()
            if ($answer -eq "Yes") { Start-Process $help }
        }
        catch { }
    }
    # Mit "irm | iex" wuerde exit das PowerShell-Fenster schliessen, darum dort throw.
    if ($PSCommandPath) { exit ([int]($Code -replace "\D", "")) }
    throw "$Code - $title"
}

$Repo = "MaelVW/KI-Nexus"
$Api = "https://api.github.com/repos/$Repo"
$Headers = @{ "User-Agent" = "KI-Nexus-Install"; "Accept" = "application/vnd.github+json" }
$Path = [IO.Path]::GetFullPath($Path)

Write-Host ""
Write-Host "KI-Nexus installieren / aktualisieren" -ForegroundColor Cyan
Write-Host "Ordner: $Path"

# ---------------------------------------------------------------- 1. Pruefen

if ((Test-Path (Join-Path $Path ".git"))) {
    Write-Host ""
    Write-Host "Das ist ein Entwickler-Ordner (git). Das Skript ueberschreibt ihn nicht." -ForegroundColor Yellow
    Write-Host "Aktualisieren mit:  git pull   und danach Start-KI-Nexus.bat"
    return
}

# Das .NET 10 SDK ist das Einzige, was man selbst installieren muss (es baut die App). Ein neueres SDK geht auch.
# Fehlt es, bricht das Skript ab, bevor es etwas laedt.
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Stop-KnInstall "KN-100" "Installiere das .NET 10 SDK (winget install Microsoft.DotNet.SDK.10) und starte die Installation nochmals."
}
$sdks = @(& dotnet --list-sdks 2>$null | ForEach-Object { ($_ -split " ")[0] } | Where-Object { $_ -match "^\d+\." })
if (-not ($sdks | Where-Object { [int]($_.Split(".")[0]) -ge 10 })) {
    $found = if ($sdks) { "Gefunden: SDK $($sdks -join ', ')." } else { "Gefunden: nur die .NET-Laufzeit, kein SDK." }
    Stop-KnInstall "KN-101" "$found Noetig ist das .NET 10 SDK (winget install Microsoft.DotNet.SDK.10)."
}

# Platz fuer Programm, Build und llama.cpp (ohne Modelle).
try {
    $drive = [IO.Path]::GetPathRoot($Path)
    $freeGb = (New-Object IO.DriveInfo $drive).AvailableFreeSpace / 1GB
}
catch { $freeGb = 999 }
if ($freeGb -lt 3) {
    Stop-KnInstall "KN-104" ("Auf {0} sind nur noch {1:N1} GB frei, noetig sind mindestens 3 GB." -f $drive, $freeGb)
}

# Caches auf dasselbe Laufwerk wie KI-Nexus, wenn das nicht das Windows-Laufwerk ist (z.B. C: ist voll):
# Python-Pakete (uv, mit PyTorch mehrere GB) und NuGet. Nur wenn der Benutzer sie nicht schon selbst gesetzt hat.
# Gilt dauerhaft fuer diesen Windows-Benutzer (Umgebungsvariablen UV_CACHE_DIR und NUGET_PACKAGES).
$systemDrive = [IO.Path]::GetPathRoot($env:SystemRoot)
if ($drive -and -not $drive.Equals($systemDrive, [StringComparison]::OrdinalIgnoreCase)) {
    $parent = Split-Path $Path -Parent
    if ([string]::IsNullOrWhiteSpace($parent)) { $parent = $Path }
    $cacheRoot = Join-Path $parent "KI-Nexus-Cache"
    foreach ($pair in @(@("UV_CACHE_DIR", "uv"), @("NUGET_PACKAGES", "nuget"))) {
        $name = $pair[0]
        $value = [Environment]::GetEnvironmentVariable($name, "User")
        if ([string]::IsNullOrWhiteSpace($value)) {
            $value = Join-Path $cacheRoot $pair[1]
            New-Item -ItemType Directory -Force -Path $value | Out-Null
            [Environment]::SetEnvironmentVariable($name, $value, "User")
            Write-Host "Cache $name -> $value (nicht auf $systemDrive)"
        }
        Set-Item -Path "Env:$name" -Value $value
    }
}

$current = $null
$props = Join-Path $Path "Directory.Build.props"
if (Test-Path $props) {
    $match = Select-String -Path $props -Pattern "<Version>([^<]+)</Version>" | Select-Object -First 1
    if ($match) { $current = $match.Matches[0].Groups[1].Value }
}

if ($FromZip) {
    Write-Host "1/4  Nehme die lokale Datei $FromZip (Test) ..."
    $release = [pscustomobject]@{ tag_name = "lokal"; body = "" }
    $Force = $true
}
else {
    Write-Host "1/4  Frage GitHub nach der neuesten Version ..."
    try {
        $release = if ($Tag) { Invoke-RestMethod -Uri "$Api/releases/tags/$Tag" -Headers $Headers } else { Invoke-RestMethod -Uri "$Api/releases/latest" -Headers $Headers }
    }
    catch {
        Stop-KnInstall "KN-200" "Keine Antwort von GitHub oder keine freigegebene Version. Internet pruefen und nochmals starten. ($($_.Exception.Message))"
    }
}
$tagName = $release.tag_name
$newVersion = $tagName.TrimStart("v", "V")
Write-Host "  Neueste Version: $newVersion$(if ($current) { "  (installiert: $current)" })"

if ($current -and ($current -eq $newVersion) -and -not $Force) {
    Write-Host "  Du hast schon die neueste Version. Nichts zu tun." -ForegroundColor Green
    return
}

if ($release.body) {
    Write-Host ""
    Write-Host "Was ist neu:" -ForegroundColor Cyan
    $lines = ($release.body -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -First 15
    $lines | ForEach-Object { Write-Host "  $_" }
    Write-Host ""
}


# ---------------------------------------------------------------- 2. Warten, bis KI-Nexus zu ist

if ($WaitForPid -gt 0) {
    Write-Host "2/4  Warte, bis KI-Nexus geschlossen ist ..."
    for ($i = 0; $i -lt 120 -and (Get-Process -Id $WaitForPid -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    if (Get-Process -Id $WaitForPid -ErrorAction SilentlyContinue) { Stop-KnInstall "KN-204" "KI-Nexus hat sich nach 60 Sekunden nicht geschlossen. Schliesse es und starte das Update nochmals." }
}
else {
    Write-Host "2/4  Pruefe, ob KI-Nexus laeuft ..."
}
while (Get-Process -Name "KI-Nexus" -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($Path, [StringComparison]::OrdinalIgnoreCase) }) {
    if ($KnNoPopup) { Stop-KnInstall "KN-204" "KI-Nexus laeuft noch aus $Path. Zuerst schliessen." }
    Read-Host "  KI-Nexus laeuft noch aus diesem Ordner. Schliesse es und druecke Enter"
}

# ---------------------------------------------------------------- 3. Laden und auspacken

Write-Host "3/4  Lade Version $newVersion ..."
$temp = Join-Path $env:TEMP "kinexus-install-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    $zip = Join-Path $temp "kinexus.zip"
    try {
        if ($FromZip) { Copy-Item $FromZip $zip } else { Invoke-WebRequest -Uri "$Api/zipball/$tagName" -Headers $Headers -OutFile $zip -UseBasicParsing }
    }
    catch { Stop-KnInstall "KN-201" "Internet pruefen und nochmals starten. ($($_.Exception.Message))" }
    try { Expand-Archive -Path $zip -DestinationPath (Join-Path $temp "x") }
    catch { Stop-KnInstall "KN-202" "Die ZIP-Datei laesst sich nicht entpacken. ($($_.Exception.Message))" }
    $source = Get-ChildItem (Join-Path $temp "x") -Directory | Select-Object -First 1
    if (-not $source -or -not (Test-Path (Join-Path $source.FullName "KI-Nexus.sln"))) { Stop-KnInstall "KN-202" "In der ZIP-Datei fehlt KI-Nexus.sln." }
    $src = $source.FullName
    if ($FromZip) {
        $newVersion = ([regex]::Match((Get-Content (Join-Path $src "Directory.Build.props") -Raw), "<Version>([^<]+)</Version>")).Groups[1].Value
    }

    # ------------------------------------------------------------ 4. Einsetzen
    Write-Host "4/4  Setze die neue Version ein (deine Daten bleiben) ..."
    New-Item -ItemType Directory -Force -Path $Path | Out-Null

    function Invoke-Robocopy([string[]]$arguments) {
        & robocopy @arguments /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { Stop-KnInstall "KN-203" "robocopy Code $LASTEXITCODE bei $($arguments[0]). Fehlt das Schreibrecht im Ordner, oder ist eine Datei offen?" }
    }

    # Reine Programm-Ordner: genau wie im Release (alte Dateien fallen weg, bin\ und obj\ baut die App neu).
    foreach ($folder in @("src", "tests", "docs", "scripts")) {
        if (Test-Path (Join-Path $src $folder)) { Invoke-Robocopy @((Join-Path $src $folder), (Join-Path $Path $folder), "/MIR") }
    }

    # python\: Skripte ersetzen, die Python-Umgebungen (.venv) bleiben.
    if (Test-Path (Join-Path $src "python")) {
        Invoke-Robocopy @((Join-Path $src "python"), (Join-Path $Path "python"), "/E", "/XD", ".venv", "__pycache__")
    }

    # kis\: nur KIs, die es noch nicht gibt. Deine eigenen und geaenderten bleiben, wie sie sind.
    if (Test-Path (Join-Path $src "kis")) {
        Invoke-Robocopy @((Join-Path $src "kis"), (Join-Path $Path "kis"), "/E", "/XC", "/XN", "/XO")
    }

    # Weitere Ordner aus dem Release (nicht data, models, engines): ergaenzen.
    $skip = @("src", "tests", "docs", "scripts", "python", "kis", "data", "models", "engines")
    Get-ChildItem $src -Directory | Where-Object { $skip -notcontains $_.Name } | ForEach-Object {
        Invoke-Robocopy @($_.FullName, (Join-Path $Path $_.Name), "/E")
    }

    # Dateien im Hauptordner (z.B. README, Start-KI-Nexus.bat, Directory.Build.props).
    Get-ChildItem $src -File | ForEach-Object { Copy-Item $_.FullName (Join-Path $Path $_.Name) -Force }
}
finally {
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "KI-Nexus $newVersion ist bereit in $Path" -ForegroundColor Green

# Desktop-Verknuepfung: bei einer neuen Installation immer, bei einem Update nur, wenn es sie schon gibt
# (wer sie geloescht hat, bekommt sie nicht ungefragt zurueck). Sie startet scripts\starten.ps1 ohne Konsolenfenster.
try {
    $shortcutPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "KI-Nexus.lnk"
    if (-not $current -or (Test-Path $shortcutPath)) {
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($shortcutPath)
        $shortcut.TargetPath = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
        $shortcut.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$(Join-Path $Path 'scripts\starten.ps1')`""
        $shortcut.WorkingDirectory = $Path
        $shortcut.IconLocation = (Join-Path $Path "src\KiNexus.App\Assets\KiNexus.ico") + ",0"
        $shortcut.WindowStyle = 7
        $shortcut.Description = "KI-Nexus starten"
        $shortcut.Save()
        Write-Host "Verknuepfung auf dem Desktop: KI-Nexus"
    }
}
catch {
    Write-Host "Die Desktop-Verknuepfung liess sich nicht anlegen ($($_.Exception.Message)). Starten geht auch mit Start-KI-Nexus.bat." -ForegroundColor Yellow
}

# Den Rest (llama.cpp, uv) holt scripts\einrichten.ps1 selbst. Aeltere Versionen haben es noch nicht,
# dort laedt Start-KI-Nexus.bat llama.cpp beim ersten Start.
$einrichten = Join-Path $Path "scripts\einrichten.ps1"
if (Test-Path $einrichten) {
    Write-Host ""
    Write-Host "Richte llama.cpp und uv ein (beim ersten Mal ca. 600 MB) ..." -ForegroundColor Cyan
    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $einrichten)
    if ($KnNoPopup) { $arguments += "-NoPopup" }
    & powershell.exe @arguments
    if ($LASTEXITCODE -ne 0) {
        # einrichten.ps1 hat die Meldung mit dem Fehlercode schon gezeigt.
        Write-Host "Einrichten fehlgeschlagen (KN-$LASTEXITCODE). Nach dem Beheben: Doppelklick auf Start-KI-Nexus.bat." -ForegroundColor Red
        if ($PSCommandPath) { exit $LASTEXITCODE }
        return
    }
}

if (-not $NoStart) {
    Write-Host "Start-KI-Nexus.bat baut die App (ca. eine halbe Minute) und startet sie ..."
    Start-Process -FilePath (Join-Path $Path "Start-KI-Nexus.bat") -WorkingDirectory $Path
}
