; Sharaf Downloader Setup - English, Light, Windows 11 Fluent tab pages, pharaonic identity.
; Build with NSIS 3.x: makensis setup.nsi  (program/ must contain the full tools incl. ffmpeg/ffprobe from the Release assets)
Unicode True
Name "Sharaf Downloader"
OutFile "SharafDownloader-Setup-2.51.0-win11.exe"
InstallDir "$LOCALAPPDATA\Programs\Sharaf Downloader"
RequestExecutionLevel user
SetCompressor lzma
BrandingText "Sharaf Downloader"
Icon "../program/assets/sharaf-downloader.ico"
UninstallIcon "../program/assets/sharaf-downloader.ico"
!include "MUI2.nsh"
!include "LogicLib.nsh"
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
  SetCtlColors $HWNDPARENT $ThemeText $ThemeBg
  ${ForEach} $1 1 3 + 1
    GetDlgItem $0 $HWNDPARENT $1
    ${If} $0 != 0
      SetCtlColors $0 $ThemeText $ThemeBg
    ${EndIf}
  ${Next}
  GetDlgItem $0 $HWNDPARENT 1034
  ${If} $0 != 0
    SetCtlColors $0 $ThemeText $ThemeBg
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1035
  ${If} $0 != 0
    SetCtlColors $0 $ThemeText $ThemeBg
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1037
  ${If} $0 != 0
    SetCtlColors $0 $ThemeText $ThemeBg
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1038
  ${If} $0 != 0
    SetCtlColors $0 $ThemeText $ThemeBg
  ${EndIf}
  GetDlgItem $0 $HWNDPARENT 1028
  ${If} $0 != 0
    SetCtlColors $0 $ThemeText $ThemeBg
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
  SetCtlColors $mui.WelcomePage $ThemeText $ThemeBg
  SetCtlColors $mui.WelcomePage.Title $ThemeText $ThemeBg
  SetCtlColors $mui.WelcomePage.Text $ThemeText $ThemeBg
  ${If} $LightMode == 1
    System::Call 'user32::LoadImageW(i 0, w "$PLUGINSDIR\finish-win11.bmp", i 0, i 164, i 314, i 0x0010) i .r0'
    SendMessage $mui.WelcomePage.Image 0x0172 0 $0
  ${EndIf}
FunctionEnd
Function ${PREFIX}ThemeFinishShow
  Call ${PREFIX}ThemeParent
  SetCtlColors $mui.FinishPage $ThemeText $ThemeBg
  SetCtlColors $mui.FinishPage.Title $ThemeText $ThemeBg
  SetCtlColors $mui.FinishPage.Text $ThemeText $ThemeBg
  ${If} $mui.FinishPage.Run != 0
    SetCtlColors $mui.FinishPage.Run $ThemeText $ThemeBg
  ${EndIf}
  ${If} $LightMode == 1
    System::Call 'user32::LoadImageW(i 0, w "$PLUGINSDIR\welcome-win11.bmp", i 0, i 164, i 314, i 0x0010) i .r0'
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
  SetCtlColors $mui.InstFilesPage $ThemeText $ThemeBg
  SetCtlColors $mui.InstFilesPage.Text $ThemeText $ThemeBg
  SetCtlColors $mui.InstFilesPage.Log $ThemeText $ThemeBg
  SetCtlColors $mui.InstFilesPage.ShowLogButton $ThemeText $ThemeBg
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
  SetCtlColors $mui.DirectoryPage $ThemeText $ThemeBg
  SetCtlColors $mui.DirectoryPage.Text $ThemeText $ThemeBg
  SetCtlColors $mui.DirectoryPage.DirectoryBox $ThemeText $ThemeBg
  SetCtlColors $mui.DirectoryPage.Directory 0x0A1A33 0xFFFFFF
  SetCtlColors $mui.DirectoryPage.BrowseButton $ThemeText $ThemeBg
  SetCtlColors $mui.DirectoryPage.SpaceRequired $ThemeText $ThemeBg
  SetCtlColors $mui.DirectoryPage.SpaceAvailable $ThemeText $ThemeBg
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

Section "Install"
  SetOutPath "$INSTDIR"
  File /r "..\program\*.*"
  CreateShortcut "$DESKTOP\Sharaf Downloader.lnk" "$INSTDIR\SharafDownloader.exe" "" "$INSTDIR\assets\sharaf-downloader.ico"
  CreateDirectory "$SMPROGRAMS\Sharaf Downloader"
  CreateShortcut "$SMPROGRAMS\Sharaf Downloader\Sharaf Downloader.lnk" "$INSTDIR\SharafDownloader.exe" "" "$INSTDIR\assets\sharaf-downloader.ico"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "DisplayName" "Sharaf Downloader"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "UninstallString" "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader" "DisplayIcon" "$INSTDIR\assets\sharaf-downloader.ico"
SectionEnd
Section "Uninstall"
  Delete "$DESKTOP\Sharaf Downloader.lnk"
  Delete "$SMPROGRAMS\Sharaf Downloader\Sharaf Downloader.lnk"
  RMDir "$SMPROGRAMS\Sharaf Downloader"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\SharafDownloader"
  RMDir /r "$INSTDIR"
SectionEnd
