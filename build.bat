@echo off
chcp 65001 >nul
setlocal
set "ROOT=%~dp0"
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "WPF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"

if not exist "%CSC%" (
    echo [ERROR] Built-in .NET Framework C# compiler not found at: %CSC%
    exit /b 1
)

if not exist "%ROOT%assets\sharaf-downloader.ico" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%scripts\make_icon.ps1"
)

set "ICON_ARG="
if exist "%ROOT%assets\sharaf-downloader.ico" (
    set "ICON_ARG=/win32icon:"%ROOT%assets\sharaf-downloader.ico""
)

"%CSC%" /nologo /target:winexe /optimize+ /utf8output /out:"%ROOT%SharafDownloader.exe" %ICON_ARG% ^
    /reference:System.dll ^
    /reference:System.Core.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Net.Http.dll ^
    /reference:System.Runtime.Serialization.dll ^
    /reference:System.Security.dll ^
    /reference:System.Windows.Forms.dll ^
    /reference:System.Xml.dll ^
    /reference:System.Xaml.dll ^
    /reference:"%WPF%\WindowsBase.dll" ^
    /reference:"%WPF%\PresentationCore.dll" ^
    /reference:"%WPF%\PresentationFramework.dll" ^
    "%ROOT%src\*.cs" > "%ROOT%build-log.txt" 2>&1

if errorlevel 1 (
    echo [ERROR] Build failed. See build-log.txt
    exit /b 1
)

echo [OK] Built "%ROOT%SharafDownloader.exe" successfully.
exit /b 0
