@echo off
rem Builds Eel-ditor and starts it. Arguments (files or folders to open) are passed on.
rem A release build compiled ahead of time: it starts in half the time of a Debug build, and building it again after a
rem change takes about 2 s more. For debugging: dotnet run --project src\EelDitor.App
echo Building Eel-ditor, this can take a minute...
dotnet publish "%~dp0src\EelDitor.App" -c Release -r win-x64 --self-contained false -o "%~dp0bin\daily" -v quiet --nologo
if errorlevel 1 (
    echo.
    echo Build failed. If Eel-ditor is already running from this folder, close it first.
    pause
    exit /b 1
)
start "" "%~dp0bin\daily\EelDitor.exe" %*
