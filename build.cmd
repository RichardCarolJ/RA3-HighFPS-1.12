@echo off
rem Builds the installer with the .NET Framework 4 compiler that ships with Windows.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (echo csc.exe not found: install .NET Framework 4.x & exit /b 1)
if not exist out mkdir out
"%CSC%" /nologo /platform:x86 /optimize /define:EN /win32manifest:src\admin.manifest /out:out\RA3-HighFPS-Installer.exe src\RA3Fps112.cs || exit /b 1
"%CSC%" /nologo /platform:x86 /optimize /win32manifest:src\admin.manifest /out:out\RA3-HighFPS-Installer-zh.exe src\RA3Fps112.cs || exit /b 1
echo Built out\RA3-HighFPS-Installer.exe (English) and out\RA3-HighFPS-Installer-zh.exe (Chinese)
