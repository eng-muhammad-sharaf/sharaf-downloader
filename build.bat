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

rem The icon is a committed asset; there is no generator script.
rem Fail loudly instead of silently building an icon-less exe.
if not exist "%ROOT%assets\sharaf-downloader.ico" (
    echo [ERROR] Icon not found: "%ROOT%assets\sharaf-downloader.ico"
    echo [ERROR] Restore assets\sharaf-downloader.ico from the repository, then re-run build.bat.
    exit /b 1
)

set "VERSION=unknown"
if exist "%ROOT%VERSION" set /p VERSION=<"%ROOT%VERSION"
echo [INFO] Building Sharaf Downloader %VERSION%

"%CSC%" /nologo /target:winexe /optimize+ /utf8output /out:"%ROOT%SharafDownloader.exe" /win32icon:"%ROOT%assets\sharaf-downloader.ico" ^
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

if not exist "%ROOT%SharafDownloader.exe" (
    echo [ERROR] Compiler reported success but SharafDownloader.exe is missing.
    exit /b 1
)

rem SHA-256 checksum next to the exe. Publish this hash with every
rem Release asset (exe, Setup, extension zips) so users can verify
rem downloads; the exe is not code-signed. CI also prints this hash
rem in the workflow job summary.
set "HASH="
for /f "skip=1 tokens=*" %%H in ('certutil -hashfile "%ROOT%SharafDownloader.exe" SHA256') do (
    if not defined HASH set "HASH=%%H"
)
if not defined HASH (
    echo [ERROR] Could not compute SHA-256 of SharafDownloader.exe with certutil.
    exit /b 1
)
set "HASH=%HASH: =%"
> "%ROOT%SharafDownloader.exe.sha256" echo %HASH%  SharafDownloader.exe

echo [OK] Built "%ROOT%SharafDownloader.exe" successfully.
echo [OK] SHA-256 %HASH%
echo [OK] Checksum written to SharafDownloader.exe.sha256 - publish it with the Release.
exit /b 0
