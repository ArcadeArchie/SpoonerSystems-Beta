@echo off
setlocal
cd /d "%~dp0"
set "DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER=1"
dotnet watch --project "src\SpoonerSystems.Desktop\SpoonerSystems.Desktop.csproj" --configuration Debug %*
