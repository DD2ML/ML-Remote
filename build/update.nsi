; ML-Remote – Update-Installer (NSIS 3): ersetzt nur die eigenen Programmdateien (app\src, app\public) und die Anleitung.
; Node.js, Bibliotheken, Hilfsprogramme, Tray-Programm, Einstellungen, Autostart und Firewall bleiben unberührt.
; Aufruf: makensis -DVERSION=1.9.52 -DMINVER=1.9.50 [-DSUFFIX=-GitHub] update.nsi
Unicode True
!include "MUI2.nsh"
!include "x64.nsh"
!include "WordFunc.nsh"
!insertmacro VersionCompare

!define APP       "ML-Remote"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\ML-Remote"
!define STAGE     "stage"
!ifndef SUFFIX
  !define SUFFIX ""
!endif

Name "${APP} Update ${VERSION}"
OutFile "ML-Remote-Update-${VERSION}${SUFFIX}.exe"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
BrandingText "${APP} Update ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=0 "ProductName" "${APP}"
VIAddVersionKey /LANG=0 "FileDescription" "${APP} Update"
VIAddVersionKey /LANG=0 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=0 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=0 "CompanyName" "DD2ML"
VIAddVersionKey /LANG=0 "LegalCopyright" "DD2ML"

!define MUI_ICON "${STAGE}\ml-remote.ico"
!define MUI_WELCOMEPAGE_TEXT "$(Welcome)"
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION StartApp
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_LANGUAGE "German"
!insertmacro MUI_LANGUAGE "English"

LangString Welcome ${LANG_GERMAN}  "Installierte Version: $InstVer$\r$\nNeue Version: ${VERSION}$\r$\n$\r$\nML-Remote wird kurz beendet, die Fernbedienung ist solange unterbrochen. Einstellungen, Benutzer und Log bleiben erhalten."
LangString Welcome ${LANG_ENGLISH} "Installed version: $InstVer$\r$\nNew version: ${VERSION}$\r$\n$\r$\nML-Remote will be stopped briefly, remote operation is interrupted meanwhile. Settings, users and log are kept."
LangString NoInst  ${LANG_GERMAN}  "ML-Remote ist auf diesem PC nicht installiert. Bitte den vollen Installer (ML-Remote-Setup) verwenden."
LangString NoInst  ${LANG_ENGLISH} "ML-Remote is not installed on this PC. Please use the full installer (ML-Remote-Setup)."
LangString TooOld  ${LANG_GERMAN}  "Installiert ist Version $InstVer. Dieses Update setzt mindestens ${MINVER} voraus. Bitte den vollen Installer (ML-Remote-Setup) verwenden."
LangString TooOld  ${LANG_ENGLISH} "Version $InstVer is installed. This update needs at least ${MINVER}. Please use the full installer (ML-Remote-Setup)."
LangString Newer   ${LANG_GERMAN}  "Installiert ist bereits die neuere Version $InstVer. Das Update wird abgebrochen."
LangString Newer   ${LANG_ENGLISH} "The newer version $InstVer is already installed. The update will be cancelled."
LangString Locked  ${LANG_GERMAN}  "Die Programmdateien sind noch in Benutzung. Bitte ML-Remote beenden und das Update erneut starten. Es wurde nichts geändert."
LangString Locked  ${LANG_ENGLISH} "The program files are still in use. Please quit ML-Remote and run the update again. Nothing was changed."

Var InstVer

Function .onInit
  SetRegView 64
  ReadRegStr $INSTDIR HKLM "Software\${APP}" "InstallDir"
  ReadRegStr $InstVer HKLM "${UNINSTKEY}" "DisplayVersion"
  ${If} $INSTDIR == ""
  ${OrIf} $InstVer == ""
  ${OrIfNot} ${FileExists} "$INSTDIR\node\node.exe"
  ${OrIfNot} ${FileExists} "$INSTDIR\app\node_modules\*.*"
    MessageBox MB_ICONSTOP "$(NoInst)" /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  ${VersionCompare} "$InstVer" "${MINVER}" $0
  ${If} $0 == 2
    MessageBox MB_ICONSTOP "$(TooOld)" /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
  ${VersionCompare} "$InstVer" "${VERSION}" $0
  ${If} $0 == 1
    MessageBox MB_ICONSTOP "$(Newer)" /SD IDOK
    SetErrorLevel 4
    Quit
  ${EndIf}
FunctionEnd

Section "Update"
  nsExec::Exec 'taskkill /IM ML-Remote.exe /T /F'
  nsExec::Exec `powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-CimInstance Win32_Process -Filter \"Name='node.exe'\" | Where-Object { $$_.ExecutablePath -like '$INSTDIR\*' } | ForEach-Object { Stop-Process -Id $$_.ProcessId -Force }"`
  Sleep 1200
  ; erst beiseitelegen: klappt das nicht, bleibt die alte Version vollständig
  RMDir /r "$INSTDIR\app\alt"
  CreateDirectory "$INSTDIR\app\alt"
  ClearErrors
  Rename "$INSTDIR\app\src" "$INSTDIR\app\alt\src"
  ${If} ${Errors}
    RMDir "$INSTDIR\app\alt"
    MessageBox MB_ICONSTOP "$(Locked)" /SD IDOK
    SetErrorLevel 5
    Quit
  ${EndIf}
  Rename "$INSTDIR\app\public" "$INSTDIR\app\alt\public"
  ${If} ${Errors}
    Rename "$INSTDIR\app\alt\src" "$INSTDIR\app\src"
    RMDir "$INSTDIR\app\alt"
    MessageBox MB_ICONSTOP "$(Locked)" /SD IDOK
    SetErrorLevel 5
    Quit
  ${EndIf}
  SetOutPath "$INSTDIR\app\src"
  File /r "${STAGE}\app\src\*.*"
  SetOutPath "$INSTDIR\app\public"
  File /r "${STAGE}\app\public\*.*"
  SetOutPath "$INSTDIR"
  File "${STAGE}\LIESMICH.md"
  RMDir /r "$INSTDIR\app\alt"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
SectionEnd

Function StartApp
  Exec '"$WINDIR\explorer.exe" "$INSTDIR\ML-Remote.exe"'
FunctionEnd
