@echo off
rem KI-Nexus per Doppelklick starten.
rem Baut die App, falls sich etwas geändert hat, und startet sie dann.
rem Dieses Fenster schliesst sich danach von selbst.

setlocal
chcp 65001 >nul
cd /d "%~dp0"

set "PROJECT=%~dp0src\KiNexus.App\KiNexus.App.csproj"
set "APP_EXE=%~dp0src\KiNexus.App\bin\Release\net10.0-windows\KI-Nexus.exe"

set "EINRICHTEN=powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\einrichten.ps1""

rem Läuft die App schon, ist die .exe gesperrt. Dann nicht bauen, sondern nur Bescheid geben.
tasklist /fi "imagename eq KI-Nexus.exe" /nh | find /i "KI-Nexus.exe" >nul
if not errorlevel 1 (
    echo KI-Nexus läuft schon. Schau in der Taskleiste nach.
    timeout /t 4 >nul
    exit /b 0
)

rem Prüft .NET 10 und lädt fehlende Teile selbst (llama.cpp, uv). Bei einem Fehler zeigt es
rem eine Windows-Meldung mit Fehlercode KN-xxx (Liste: docs\13-Fehlercodes.md).
%EINRICHTEN%
if errorlevel 1 (
    echo.
    echo Einrichten fehlgeschlagen. Den Fehlercode findest du in docs\13-Fehlercodes.md.
    pause
    exit /b 1
)

echo KI-Nexus wird vorbereitet ...
if not exist "%~dp0data\logs" mkdir "%~dp0data\logs"
dotnet build "%PROJECT%" -c Release --nologo -v quiet "-flp:LogFile=%~dp0data\logs\build.log;Verbosity=minimal"
if errorlevel 1 (
    echo.
    echo Der Build ist fehlgeschlagen. Die Fehler stehen oben und in data\logs\build.log.
    %EINRICHTEN% -Melde KN-102 -Detail "Die Fehler stehen im schwarzen Fenster und in data\logs\build.log."
    pause
    exit /b 1
)

start "" "%APP_EXE%"
endlocal
