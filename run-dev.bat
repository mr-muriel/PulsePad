@echo off
cd /d "%~dp0"
dotnet run --project PulsePad.csproj -c Debug
pause
