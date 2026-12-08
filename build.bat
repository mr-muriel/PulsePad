@echo off
chcp 65001 >nul
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo [!] .NET 8 SDK not found. Opening download page...
  start "" https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)
for %%P in (PulsePad.exe DazzlePad.exe) do (
  tasklist /fi "imagename eq %%P" 2>nul | find /i "%%P" >nul
  if not errorlevel 1 (
    echo %%P is running - closing it to replace the exe...
    taskkill /im %%P >nul 2>nul
    timeout /t 3 /nobreak >nul
    taskkill /f /im %%P >nul 2>nul
    timeout /t 1 /nobreak >nul
  )
)
rem old exe files must not get into the installer (the data folder stays)
if exist dist\*.exe del /q dist\*.exe
if exist dist\*.pdb del /q dist\*.pdb

echo [1/2] Building PulsePad...
dotnet publish PulsePad.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
if errorlevel 1 goto fail

echo [2/2] Building installer...
if exist release rmdir /s /q release
dotnet build Installer\PulsePadSetup.csproj -c Release -o release\bin
if errorlevel 1 goto fail
copy /y release\bin\PulsePad-Setup.exe release\PulsePad-Setup.exe >nul
rmdir /s /q release\bin

echo.
echo Done:
echo   release\PulsePad-Setup.exe  - installer (run it)
echo   dist\PulsePad.exe           - portable exe
start "" explorer "%~dp0release"
pause
exit /b 0

:fail
echo.
echo [!] Build failed. Copy the error text above and send it to Claude.
pause
exit /b 1
