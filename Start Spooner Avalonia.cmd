@echo off
setlocal
set "project=%~dp0src\SpoonerSystems.Desktop"
set "app=%project%\bin\Release\net10.0-windows10.0.19041.0\SpoonerSystems.Desktop.exe"
if not exist "%app%" (
    dotnet build "%project%\SpoonerSystems.Desktop.csproj" -c Release
    if errorlevel 1 (
        pause
        exit /b 1
    )
)
start "" "%app%"
