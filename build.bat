@echo off
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /codepage:65001 /platform:x64 /optimize+ /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:DCSubtitle.exe TrayApp.cs CaptionBridge.cs ProcessLoopback.cs
if errorlevel 1 (echo Build failed.) else (echo Built DCSubtitle.exe)
pause
