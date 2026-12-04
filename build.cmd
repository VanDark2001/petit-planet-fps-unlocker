@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe not found at %CSC%
  pause
  exit /b 1
)
"%CSC%" /nologo /target:winexe /platform:x64 /codepage:65001 /win32manifest:app.manifest /win32icon:icon.ico /out:PetitPlanetFPS.exe src\FpsUnlocker.cs /r:System.Windows.Forms.dll /r:System.Drawing.dll
if errorlevel 1 (
  echo BUILD FAILED. If PetitPlanetFPS.exe is running, close it and try again.
  pause
  exit /b 1
)
echo.
echo BUILD SUCCEEDED: PetitPlanetFPS.exe
echo SHA256 of your build:
certutil -hashfile PetitPlanetFPS.exe SHA256
pause
