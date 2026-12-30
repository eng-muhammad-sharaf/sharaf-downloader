; Sharaf Downloader Setup - English, Light, Windows 11 Fluent tab pages, pharaonic identity.
; Build with NSIS 3.x: makensis setup.nsi  (program/ must contain the full tools incl. ffmpeg/ffprobe from the Release assets)
Unicode True
Name "Sharaf Downloader"
OutFile "SharafDownloader-Setup-2.51.7-win11-light.exe"
VIProductVersion "2.51.7.0"
VIAddVersionKey "ProductName" "Sharaf Downloader"
VIAddVersionKey "FileVersion" "2.51.7.0"
VIAddVersionKey "ProductVersion" "2.51.7"
InstallDir "$LOCALAPPDATA\Programs\Sharaf Downloader"
RequestExecutionLevel user
SetCompressor lzma
BrandingText "Sharaf Downloader"
SetFont "Segoe UI" 10
Icon "../program/assets/sharaf-downloader.ico"
UninstallIcon "../program/assets/sharaf-downloader.ico"
!include "MUI2.nsh"
!include "LogicLib.nsh"
; --- Compile-time checks: refuse to build an installer missing essentials ---
!if /FileExists "..\program\SharafDownloader.exe"
!else
  !error "program\SharafDownloader.exe is missing - build/populate program\ before makensis"
!endif
!if /FileExists "..\program\assets\sharaf-downloader.ico"
!else
  !error "program\assets\sharaf-downloader.ico is missing"
!endif
; Deferred (needs a Windows/NSIS test pass before enabling): remembering a
; previous custom install dir, CPU-arch check, code signing (no certificate
; purchase). The running-app check below warns and lets the user retry; it
; never force-kills the program.
Var LightMode
Var ThemeBg
Var ThemeText
!define MUI_ICON "../program/assets/sharaf-downloader.ico"
!define MUI_UNICON "../program/assets/sharaf-downloader.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "installer-ui\welcome-win11.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "installer-ui\welcome-win11.bmp"
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_BITMAP "installer-ui\header-win11.bmp"
!define MUI_HEADERIMAGE_RIGHT
!define MUI_BGCOLOR F3F0E6
!define MUI_TEXTCOLOR 0A1A33
!define MUI_WELCOMEPAGE_TITLE "Sharaf Downloader"
!define MUI_WELCOMEPAGE_TEXT "Welcome to the Sharaf Downloader installer.$\r$\n$\r$\nThis wizard will install the program on your computer together with all download tools and the browser extension.$\r$\n$\r$\nClick Next to continue."
!define MUI_FINISHPAGE_TITLE "Installation complete"
!define MUI_FINISHPAGE_TEXT "Sharaf Downloader has been installed successfully.$\r$\n$\r$\nClick Finish to start the program."
!define MUI_FINISHPAGE_RUN "$INSTDIR\SharafDownloader.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Run Sharaf Downloader"
!define MUI_PAGE_CUSTOMFUNCTION_SHOW ThemeWelcomeShow
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_CUSTOMFUNCTION_SHOW ThemeDirectoryShow
!insertmacro MUI_PAGE_DIRECTORY
!define MUI_PAGE_CUSTOMFUNCTION_SHOW ThemeInstFilesShow
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_SHOW ThemeFinishShow
!insertmacro MUI_PAGE_FINISH
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.ThemeWelcomeShow
!insertmacro MUI_UNPAGE_WELCOME
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.ThemeInstFilesShow
!insertmacro MUI_UNPAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.ThemeFinishShow
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "English"

; --- Follow Windows app mode: AppsUseLightTheme 1=light (papyrus), 0=dark (navy) ---
!macro DETECT_THEME PREFIX
Function ${PREFIX}DetectTheme
  StrCpy $LightMode 1
  StrCpy $ThemeBg "0xF3F0E6"
  StrCpy $ThemeText "0x0A1A33"
FunctionEnd
Function ${PREFIX}ThemeParent
  ${ForEach} $1 1 3 + 1
    GetDlgItem $0 $HWNDPARENT $1
    ${If} $0 != 0
    ${EndIf}
  ${Next}
  GetDlgItem $0 $HWNDPARENT 1034
  ${If} $0 != 0
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1035
  ${If} $0 != 0
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1037
  ${If} $0 != 0
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1038
  ${If} $0 != 0
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1028
  ${If} $0 != 0
  ${EndIf}
  ${If} $LightMode == 1
    GetDlgItem $1 $HWNDPARENT 1046
    ${If} $1 != 0
      System::Call 'user32::LoadImageW(i 0, w "$PLUGINSDIR\header-win11.bmp", i 0, i 150, i 57, i 0x0010) i .r0'
      SendMessage $1 0x0172 0 $0
    ${EndIf}
  ${EndIf}
FunctionEnd
Function ${PREFIX}ThemeWelcomeShow
  Call ${PREFIX}ThemeParent
  ${If} $LightMode == 1
    System::Call 'user32::LoadImageW(i 0, w "$PLUGINSDIR\welcome-win11.bmp", i 0, i 164, i 314, i 0x0010) i .r0'
    SendMessage $mui.WelcomePage.Image 0x0172 0 $0
  ${EndIf}
FunctionEnd
Function ${PREFIX}ThemeFinishShow
  Call ${PREFIX}ThemeParent
  ${If} $mui.FinishPage.Run != 0
  ${EndIf}
  ${If} $LightMode == 1
    System::Call 'user32::LoadImageW(i 0, w "$PLUGINSDIR\finish-win11.bmp", i 0, i 164, i 314, i 0x0010) i .r0'
    SendMessage $mui.FinishPage.Image 0x0172 0 $0
  ${EndIf}
FunctionEnd
Function ${PREFIX}ThemeInstFilesShow
  Call ${PREFIX}ThemeParent
  GetDlgItem $1 $HWNDPARENT 1046
  ${If} $1 != 0
    System::Call 'user32::LoadImageW(i 0, w "$PLUGINSDIR\header-win11-install.bmp", i 0, i 150, i 57, i 0x0010) i .r0'
    SendMessage $1 0x0172 0 $0
  ${EndIf}
FunctionEnd
!macroend
!insertmacro DETECT_THEME ""
Function ThemeDirectoryShow
  Call ThemeParent
  GetDlgItem $1 $HWNDPARENT 1046
  ${If} $1 != 0
    System::Call 'user32::LoadImageW(i 0, w "$PLUGINSDIR\header-win11-location.bmp", i 0, i 150, i 57, i 0x0010) i .r0'
    SendMessage $1 0x0172 0 $0
  ${EndIf}
FunctionEnd
!insertmacro DETECT_THEME "un."
Function .onInit
  InitPluginsDir
  File /oname=$PLUGINSDIR\welcome-win11.bmp "installer-ui\welcome-win11.bmp"
  File /oname=$PLUGINSDIR\header-win11.bmp "installer-ui\header-win11.bmp"
  File /oname=$PLUGINSDIR\finish-win11.bmp "installer-ui\finish-win11.bmp"
  File /oname=$PLUGINSDIR\header-win11-location.bmp "installer-ui\header-win11-location.bmp"
  File /oname=$PLUGINSDIR\header-win11-install.bmp "installer-ui\header-win11-install.bmp"
  Call DetectTheme
FunctionEnd
Function un.onInit
  InitPluginsDir
  File /oname=$PLUGINSDIR\welcome-win11.bmp "installer-ui\welcome-win11.bmp"
  File /oname=$PLUGINSDIR\header-win11.bmp "installer-ui\header-win11.bmp"
  File /oname=$PLUGINSDIR\finish-win11.bmp "installer-ui\finish-win11.bmp"
  File /oname=$PLUGINSDIR\header-win11-location.bmp "installer-ui\header-win11-location.bmp"
  File /oname=$PLUGINSDIR\header-win11-install.bmp "installer-ui\header-win11-install.bmp"
  Call un.DetectTheme
FunctionEnd

; --- Warn (retry/cancel) if the installed exe is locked by a running copy ---
; Opening the exe for append fails while Windows runs it. This never kills
; the program; the user closes it from the tray (Quit) and retries.
!macro CHECK_NOT_RUNNING PREFIX
Function ${PREFIX}CheckAppNotRunning
  ${If} ${FileExists} "$INSTDIR\SharafDownloader.exe"
    retry_check:
      ClearErrors
      FileOpen $0 "$INSTDIR\SharafDownloader.exe" a
      ${If} ${Errors}
        MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Sharaf Downloader appears to be running (or its exe is locked). Close it fully from the tray icon (right-click, Quit), then choose Retry. Choose Cancel to abort." IDRETRY retry_check
        Abort
      ${Else}
        FileClose $0
      ${EndIf}
  ${EndIf}
FunctionEnd
!macroend
!insertmacro CHECK_NOT_RUNNING ""
!insertmacro CHECK_NOT_RUNNING "un."

; Refuse a non-empty folder that is not already a Sharaf Downloader install,
; so install/uninstall can never take over an unrelated user folder.
; Allowed: new/empty folder, folder with our ownership marker, or a legacy
; install (exe present, from before the marker existed).
Function .onVerifyInstDir
  ${If} ${FileExists} "$INSTDIR\.sharaf-downloader-install"
    Return
  ${EndIf}
  ${If} ${FileExists} "$INSTDIR\SharafDownloader.exe"
    Return
  ${EndIf}
  FindFirst $0 $1 "$INSTDIR\*.*"
  verify_loop:
    StrCmp $1 "" verify_done
    StrCmp $1 "." verify_next
    StrCmp $1 ".." verify_next
    FindClose $0
    Abort
  verify_next:
    FindNext $0 $1
    Goto verify_loop
  verify_done:
  FindClose $0
FunctionEnd

Section "Install"
  Call CheckAppNotRunning
  SetOutPath "$INSTDIR"
  File /r "..\program\*.*"
  ; Ownership marker: the uninstaller deletes this folder only if it is here.
  FileOpen $0 "$INSTDIR\.sharaf-downloader-install" w
  FileWrite $0 "Sharaf Downloader install folder. The uninstaller only deletes a folder containing this marker.$\r$\n"
  FileClose $0
  CreateShortcut "$DESKTOP\Sharaf Downloader.lnk" "$INSTDIR\SharafDownloader.exe" "" "$INSTDIR\assets\sharaf-downloader.ico"
  CreateDirectory "$SMPROGRAMS\Sharaf Downloader"
  CreateShortcut "$SMPROGRAMS\Sharaf Downloader\Sharaf Downloader.lnk" "$INSTDIR\SharafDownloader.exe" "" "$INSTDIR\assets\sharaf-downloader.ico"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "DisplayName" "Sharaf Downloader"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "DisplayVersion" "2.51.7"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "DisplayIcon" "$INSTDIR\assets\sharaf-downloader.ico"
SectionEnd
Section "Uninstall"
  ; Safety first, before touching shortcuts/registry: only ever delete a
  ; folder that carries our ownership marker (never a user-chosen folder
  ; that merely happens to be $INSTDIR).
  StrCmp $INSTDIR "" uninstall_refuse
  ${IfNot} ${FileExists} "$INSTDIR\.sharaf-downloader-install"
    Goto uninstall_refuse
  ${EndIf}
  Goto uninstall_ok
  uninstall_refuse:
    MessageBox MB_OK|MB_ICONSTOP "Refusing to delete $INSTDIR: it does not contain the Sharaf Downloader install marker, so it may not be the install folder. Nothing was deleted. Remove the program folder manually if you are sure."
    Abort
  uninstall_ok:
  Call un.CheckAppNotRunning
  Delete "$DESKTOP\Sharaf Downloader.lnk"
  Delete "$SMPROGRAMS\Sharaf Downloader\Sharaf Downloader.lnk"
  RMDir "$SMPROGRAMS\Sharaf Downloader"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader"
  RMDir /r "$INSTDIR"
SectionEnd
