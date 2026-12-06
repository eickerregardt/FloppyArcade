@echo off
cd /d "%~dp0"
set CSC=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo Could not find the .NET Framework compiler.
  pause
  exit /b 1
)
"%CSC%" /nologo /target:winexe /codepage:65001 /out:FloppyArcade.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.Security.dll FloppyArcade.cs
if errorlevel 1 (
  echo.
  echo BUILD FAILED - copy the messages above and send them to Claude.
  pause
  exit /b 1
)
echo.
echo Built FloppyArcade.exe - starting it now.
start "" FloppyArcade.exe
