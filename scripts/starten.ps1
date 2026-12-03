<#
.SYNOPSIS
    Startet KI-Nexus mit einem kleinen Startfenster (Logo-Animation) statt einem schwarzen Konsolenfenster.

.DESCRIPTION
    Die Desktop-Verknüpfung und Start-KI-Nexus.bat starten dieses Skript ohne Konsolenfenster
    (powershell -WindowStyle Hidden). Was es macht:
    1. Läuft KI-Nexus schon, holt es das Fenster nach vorne und endet.
    2. Zeigt das Startfenster: Ein Punkt zeichnet das Sechseck, wandert in die Mitte und zieht die drei Fäden.
    3. Im Hintergrund: scripts\einrichten.ps1 (prüft .NET, llama.cpp, uv), dann der Build der App (nur was sich geändert hat).
    4. Startet KI-Nexus.exe und schliesst das Startfenster, sobald das Hauptfenster da ist.
    Fehler zeigt einrichten.ps1 als Windows-Meldung mit Code KN-xxx (Build: KN-102, Log in data\logs\build.log).
#>
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\KiNexus.App\KiNexus.App.csproj"
$appExe = Join-Path $root "src\KiNexus.App\bin\Release\net10.0-windows10.0.19041.0\KI-Nexus.exe"
$einrichten = Join-Path $PSScriptRoot "einrichten.ps1"
$logDir = Join-Path $root "data\logs"
$powershell = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"

# ---------------------------------------------------------------- 1. Läuft es schon?
$running = Get-Process -Name "KI-Nexus" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($running) {
    try { (New-Object -ComObject WScript.Shell).AppActivate($running.Id) | Out-Null } catch { }
    exit 0
}

# ---------------------------------------------------------------- 2. Startfenster
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase

# Akzentfarbe aus den Einstellungen (wie in der App), sonst das Standard-Cyan.
$accent = "#00E5FF"
try {
    $settingsFile = Join-Path $root "data\settings.json"
    if (Test-Path $settingsFile) {
        $match = [regex]::Match((Get-Content $settingsFile -Raw), '"accentColor"\s*:\s*"(#[0-9A-Fa-f]{6})"')
        if ($match.Success) { $accent = $match.Groups[1].Value }
    }
}
catch { }

# Das Logo wie in der Titelleiste (24 x 24): Sechseck, drei Fäden von der Mitte zu drei Ecken, Punkt in der Mitte.
# Ablauf: Punkt erscheint (0.0 s) > zeichnet das Sechseck (0.3 bis 1.5 s) > wandert in die Mitte (bis 1.85 s)
# > zieht die drei Fäden (bis 2.35 s) > Name erscheint. Danach pulsiert der Punkt leise, bis die App da ist.
$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="KI-Nexus" Width="200" Height="260" WindowStyle="None" AllowsTransparency="True" Background="Transparent"
        ResizeMode="NoResize" WindowStartupLocation="CenterScreen" ShowInTaskbar="True">
    <Window.Triggers>
        <EventTrigger RoutedEvent="Window.Loaded">
            <BeginStoryboard>
                <Storyboard>
                    <DoubleAnimation Storyboard.TargetName="Dot" Storyboard.TargetProperty="Opacity" From="0" To="1" Duration="0:0:0.3" />
                    <DoubleAnimation Storyboard.TargetName="Hexagon" Storyboard.TargetProperty="StrokeDashOffset" From="29" To="0" BeginTime="0:0:0.3" Duration="0:0:1.2" />
                    <DoubleAnimationUsingPath Storyboard.TargetName="Dot" Storyboard.TargetProperty="(UIElement.RenderTransform).(TranslateTransform.X)"
                                              Source="X" BeginTime="0:0:0.3" Duration="0:0:1.2">
                        <DoubleAnimationUsingPath.PathGeometry><PathGeometry Figures="M12,3.5 L19.4,7.75 L19.4,16.25 L12,20.5 L4.6,16.25 L4.6,7.75 Z" /></DoubleAnimationUsingPath.PathGeometry>
                    </DoubleAnimationUsingPath>
                    <DoubleAnimationUsingPath Storyboard.TargetName="Dot" Storyboard.TargetProperty="(UIElement.RenderTransform).(TranslateTransform.Y)"
                                              Source="Y" BeginTime="0:0:0.3" Duration="0:0:1.2">
                        <DoubleAnimationUsingPath.PathGeometry><PathGeometry Figures="M12,3.5 L19.4,7.75 L19.4,16.25 L12,20.5 L4.6,16.25 L4.6,7.75 Z" /></DoubleAnimationUsingPath.PathGeometry>
                    </DoubleAnimationUsingPath>
                    <DoubleAnimation Storyboard.TargetName="Dot" Storyboard.TargetProperty="(UIElement.RenderTransform).(TranslateTransform.Y)"
                                     To="12" BeginTime="0:0:1.5" Duration="0:0:0.35">
                        <DoubleAnimation.EasingFunction><CubicEase EasingMode="EaseInOut" /></DoubleAnimation.EasingFunction>
                    </DoubleAnimation>
                    <DoubleAnimation Storyboard.TargetName="ThreadTop" Storyboard.TargetProperty="StrokeDashOffset" From="8" To="0" BeginTime="0:0:1.85" Duration="0:0:0.5" />
                    <DoubleAnimation Storyboard.TargetName="ThreadRight" Storyboard.TargetProperty="StrokeDashOffset" From="8" To="0" BeginTime="0:0:1.85" Duration="0:0:0.5" />
                    <DoubleAnimation Storyboard.TargetName="ThreadLeft" Storyboard.TargetProperty="StrokeDashOffset" From="8" To="0" BeginTime="0:0:1.85" Duration="0:0:0.5" />
                    <DoubleAnimation Storyboard.TargetName="AppName" Storyboard.TargetProperty="Opacity" From="0" To="1" BeginTime="0:0:2.2" Duration="0:0:0.4" />
                    <DoubleAnimation Storyboard.TargetName="Status" Storyboard.TargetProperty="Opacity" From="0" To="1" BeginTime="0:0:2.4" Duration="0:0:0.4" />
                </Storyboard>
            </BeginStoryboard>
            <BeginStoryboard>
                <Storyboard BeginTime="0:0:2.6" RepeatBehavior="Forever" AutoReverse="True">
                    <DoubleAnimation Storyboard.TargetName="Glow" Storyboard.TargetProperty="Opacity" From="0.15" To="0.6" Duration="0:0:0.9" />
                </Storyboard>
            </BeginStoryboard>
        </EventTrigger>
    </Window.Triggers>
    <Border CornerRadius="18" Background="#0A0E13" BorderBrush="#22303C" BorderThickness="1" Margin="10">
        <Border.Effect>
            <DropShadowEffect BlurRadius="18" ShadowDepth="0" Opacity="0.55" Color="Black" />
        </Border.Effect>
        <Grid>
            <Grid.RowDefinitions>
                <RowDefinition Height="*" />
                <RowDefinition Height="Auto" />
                <RowDefinition Height="Auto" />
            </Grid.RowDefinitions>
            <Viewbox Width="104" Height="104" VerticalAlignment="Center" Margin="0,18,0,0">
                <Canvas Width="24" Height="24" ClipToBounds="False">
                    <Path x:Name="Hexagon" Stroke="$accent" StrokeThickness="1.8" StrokeLineJoin="Round" StrokeDashArray="29 29" StrokeDashOffset="29"
                          Data="M12,3.5 L19.4,7.75 L19.4,16.25 L12,20.5 L4.6,16.25 L4.6,7.75 Z" />
                    <Path x:Name="ThreadTop" Stroke="$accent" StrokeThickness="1.1" Opacity="0.8" StrokeDashArray="8 8" StrokeDashOffset="8" Data="M12,12 L12,3.5" />
                    <Path x:Name="ThreadRight" Stroke="$accent" StrokeThickness="1.1" Opacity="0.8" StrokeDashArray="8 8" StrokeDashOffset="8" Data="M12,12 L19.4,16.25" />
                    <Path x:Name="ThreadLeft" Stroke="$accent" StrokeThickness="1.1" Opacity="0.8" StrokeDashArray="8 8" StrokeDashOffset="8" Data="M12,12 L4.6,16.25" />
                    <Ellipse x:Name="Glow" Canvas.Left="8.5" Canvas.Top="8.5" Width="7" Height="7" Fill="$accent" Opacity="0">
                        <Ellipse.Effect><BlurEffect Radius="3" /></Ellipse.Effect>
                    </Ellipse>
                    <Ellipse x:Name="Dot" Canvas.Left="-1.6" Canvas.Top="-1.6" Width="3.2" Height="3.2" Fill="$accent" Opacity="0">
                        <Ellipse.RenderTransform><TranslateTransform X="12" Y="3.5" /></Ellipse.RenderTransform>
                    </Ellipse>
                </Canvas>
            </Viewbox>
            <TextBlock x:Name="AppName" Grid.Row="1" Text="KI-Nexus" Foreground="#E6F1F5" FontFamily="Segoe UI Variable Display, Segoe UI"
                       FontSize="18" FontWeight="SemiBold" HorizontalAlignment="Center" Opacity="0" />
            <TextBlock x:Name="Status" Grid.Row="2" Text="Wird vorbereitet …" Foreground="#8A9BA8" FontFamily="Segoe UI"
                       FontSize="11" HorizontalAlignment="Center" Margin="0,4,0,22" Opacity="0" />
        </Grid>
    </Border>
</Window>
"@

$window = [Windows.Markup.XamlReader]::Parse($xaml)
$status = $window.FindName("Status")
$icon = Join-Path $root "src\KiNexus.App\Assets\KiNexus.ico"
if (Test-Path $icon) {
    try { $window.Icon = [Windows.Media.Imaging.BitmapFrame]::Create([Uri]$icon) } catch { }
}
$window.Add_MouseLeftButtonDown({ try { $window.DragMove() } catch { } })

# ---------------------------------------------------------------- 3. und 4. Einrichten, bauen, starten
# Ein Timer prüft alle 200 ms, wie weit es ist. So bleibt die Animation flüssig (kein Warten im Fenster-Thread).
$script:step = "einrichten"
$script:process = $null
$script:app = $null
$script:exitCode = 0
$clock = [Diagnostics.Stopwatch]::StartNew()
$introSeconds = 2.7   # Die Animation soll einmal ganz zu sehen sein.

function Start-Hidden([string]$file, [string]$arguments) {
    $p = Start-Process -FilePath $file -ArgumentList $arguments -WorkingDirectory $root -WindowStyle Hidden -PassThru
    $null = $p.Handle   # Ohne Handle kennt PowerShell 5.1 den Exit-Code später nicht.
    return $p
}

function Stop-Start([int]$code) {
    $script:exitCode = $code
    $script:step = "fertig"
    $window.Close()
}

$timer = New-Object Windows.Threading.DispatcherTimer
$timer.Interval = [TimeSpan]::FromMilliseconds(200)
$timer.Add_Tick({
    try {
        switch ($script:step) {
            "einrichten" {
                if (-not $script:process) {
                    $script:process = Start-Hidden $powershell "-NoProfile -ExecutionPolicy Bypass -File `"$einrichten`""
                }
                elseif (-not $script:process.HasExited) {
                    # Normal unter einer Sekunde. Dauert es länger, lädt einrichten.ps1 gerade llama.cpp oder uv.
                    if ($clock.Elapsed.TotalSeconds -gt 5) { $status.Text = "Lädt fehlende Teile …" }
                }
                else {
                    # Bei einem Fehler hat einrichten.ps1 die Meldung mit dem Code schon gezeigt.
                    if ($script:process.ExitCode -ne 0) { Stop-Start $script:process.ExitCode; return }
                    New-Item -ItemType Directory -Force -Path $logDir | Out-Null
                    $status.Text = "Wird gebaut …"
                    $script:process = Start-Hidden "dotnet" "build `"$project`" -c Release --nologo -v quiet `"-flp:LogFile=$logDir\build.log;Verbosity=minimal`""
                    $script:step = "bauen"
                }
            }
            "bauen" {
                if ($script:process.HasExited) {
                    if ($script:process.ExitCode -ne 0) {
                        $window.Hide()
                        $melde = Start-Hidden $powershell "-NoProfile -ExecutionPolicy Bypass -File `"$einrichten`" -Melde KN-102 -Detail `"Die Fehler stehen in data\logs\build.log.`""
                        $melde.WaitForExit()
                        Stop-Start 102
                        return
                    }
                    $status.Text = "Startet …"
                    $script:app = Start-Process -FilePath $appExe -WorkingDirectory $root -PassThru
                    $script:step = "warten"
                }
            }
            "warten" {
                # Fertig, wenn das Hauptfenster da ist (oder die App gleich wieder zu ist: Fehler zeigt sie selbst).
                $script:app.Refresh()
                $ready = $script:app.HasExited -or $script:app.MainWindowHandle -ne [IntPtr]::Zero
                if (($ready -and $clock.Elapsed.TotalSeconds -ge $introSeconds) -or $clock.Elapsed.TotalSeconds -gt 180) {
                    Stop-Start 0
                }
            }
        }
    }
    catch {
        $timer.Stop()
        $window.Hide()
        $detail = ($_.Exception.Message -replace '"', "'")
        $melde = Start-Hidden $powershell "-NoProfile -ExecutionPolicy Bypass -File `"$einrichten`" -Melde KN-900 -Detail `"Start: $detail`""
        $melde.WaitForExit()
        Stop-Start 900
    }
})
$window.Add_Closed({ $timer.Stop() })
$timer.Start()
$null = $window.ShowDialog()
exit $script:exitCode
