; ML-Remote – Windows-Installer (NSIS 3)
Unicode True
!include "MUI2.nsh"
!include "x64.nsh"

!define APP      "ML-Remote"
!define VERSION  "1.9.49"
!define PUBLISHER "DD2ML"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\ML-Remote"
!define STAGE    "stage"

Name "${APP} ${VERSION}"
OutFile "ML-Remote-Setup-${VERSION}.exe"
InstallDir "$PROGRAMFILES64\${APP}"
InstallDirRegKey HKLM "Software\${APP}" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
BrandingText "${APP} ${VERSION}"

VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=0 "ProductName" "${APP}"
VIAddVersionKey /LANG=0 "FileDescription" "${APP} Setup"
VIAddVersionKey /LANG=0 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=0 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=0 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=0 "LegalCopyright" "${PUBLISHER}"

!define MUI_ICON   "${STAGE}\ml-remote.ico"
!define MUI_UNICON "${STAGE}\ml-remote.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_SMALLDESC
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION StartApp
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\LIESMICH.md"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION ShowReadme

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "German"
!insertmacro MUI_LANGUAGE "English"

LangString SecMain   ${LANG_GERMAN}  "ML-Remote (erforderlich)"
LangString SecMain   ${LANG_ENGLISH} "ML-Remote (required)"
LangString SecDesk   ${LANG_GERMAN}  "Desktop-Verknüpfung"
LangString SecDesk   ${LANG_ENGLISH} "Desktop shortcut"
LangString SecAuto   ${LANG_GERMAN}  "Autostart bei der Anmeldung"
LangString SecAuto   ${LANG_ENGLISH} "Start at logon"
LangString SecFw     ${LANG_GERMAN}  "Windows-Firewall freigeben"
LangString SecFw     ${LANG_ENGLISH} "Allow through Windows Firewall"
LangString DescMain  ${LANG_GERMAN}  "Server, Tray-Programm und Node.js-Laufzeit."
LangString DescMain  ${LANG_ENGLISH} "Server, tray program and Node.js runtime."
LangString DescDesk  ${LANG_GERMAN}  "Verknüpfung auf dem Desktop."
LangString DescDesk  ${LANG_ENGLISH} "Shortcut on the desktop."
LangString DescAuto  ${LANG_GERMAN}  "ML-Remote startet automatisch nach der Windows-Anmeldung."
LangString DescAuto  ${LANG_ENGLISH} "ML-Remote starts automatically after Windows logon."
LangString DescFw    ${LANG_GERMAN}  "Erlaubt Browser-Zugriffe aus dem Netz und FlexRadio-UDP-Daten."
LangString DescFw    ${LANG_ENGLISH} "Allows browser access from the network and FlexRadio UDP data."
LangString Readme    ${LANG_GERMAN}  "Anleitung"
LangString Readme    ${LANG_ENGLISH} "Manual"
LangString Uninst    ${LANG_GERMAN}  "ML-Remote deinstallieren"
LangString Uninst    ${LANG_ENGLISH} "Uninstall ML-Remote"
LangString DelData   ${LANG_GERMAN}  "Auch Einstellungen, Benutzer, Logbuch und Protokolle in $APPDATA\ML-Remote löschen?$\n$\nTipp: Vorher im Op Desk einen ADIF-Export machen."
LangString DelData   ${LANG_ENGLISH} "Also delete settings, users, logbook and logs in $APPDATA\ML-Remote?$\n$\nTip: export ADIF from the Op Desk first."

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "ML-Remote benötigt 64-Bit-Windows / requires 64-bit Windows."
    Abort
  ${EndIf}
  SetRegView 64
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

!macro StopRunning
  ; Tray-Programm beenden (der Server endet über das Job-Objekt mit) und übrig gebliebene node.exe aus dem Programmordner
  nsExec::Exec 'taskkill /IM ML-Remote.exe /T /F'
  nsExec::Exec `powershell -NoProfile -ExecutionPolicy Bypass -Command "Get-CimInstance Win32_Process -Filter \"Name='node.exe'\" | Where-Object { $$_.ExecutablePath -like '$INSTDIR\*' } | ForEach-Object { Stop-Process -Id $$_.ProcessId -Force }"`
  Sleep 1200
!macroend

Section "!$(SecMain)" SEC_MAIN
  SectionIn RO
  !insertmacro StopRunning
  ; Reste der portablen Version 1.0 (Autostart-Aufgabe) entfernen
  nsExec::Exec 'schtasks /Delete /TN "ML-Remote" /F'

  SetOutPath "$INSTDIR"
  ; alte Programmdateien ersetzen (Daten liegen in ProgramData und bleiben)
  RMDir /r "$INSTDIR\app"
  File "${STAGE}\ML-Remote.exe"
  File "${STAGE}\ml-remote.ico"
  File "${STAGE}\LIESMICH.md"
  SetOutPath "$INSTDIR\node"
  File "${STAGE}\node\node.exe"
  SetOutPath "$INSTDIR\app"
  File /r "${STAGE}\app\*.*"

  ; Datenordner anlegen und für alle Benutzer beschreibbar machen
  SetShellVarContext all
  CreateDirectory "$APPDATA\ML-Remote"
  nsExec::Exec 'icacls "$APPDATA\ML-Remote" /grant *S-1-5-32-545:(OI)(CI)M /T /C /Q'

  ; Startmenü
  CreateDirectory "$SMPROGRAMS\ML-Remote"
  CreateShortcut "$SMPROGRAMS\ML-Remote\ML-Remote.lnk" "$INSTDIR\ML-Remote.exe" "" "$INSTDIR\ml-remote.ico"
  CreateShortcut "$SMPROGRAMS\ML-Remote\$(Readme).lnk" "$WINDIR\notepad.exe" '"$INSTDIR\LIESMICH.md"'
  CreateShortcut "$SMPROGRAMS\ML-Remote\$(Uninst).lnk" "$INSTDIR\Uninstall.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "Software\${APP}" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayName" "${APP}"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\ml-remote.ico"
  WriteRegStr HKLM "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoRepair" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "EstimatedSize" 125000
SectionEnd

Section "$(SecDesk)" SEC_DESK
  SetShellVarContext all
  CreateShortcut "$DESKTOP\ML-Remote.lnk" "$INSTDIR\ML-Remote.exe" "" "$INSTDIR\ml-remote.ico"
SectionEnd

Section "$(SecAuto)" SEC_AUTO
  SetShellVarContext all
  CreateShortcut "$SMSTARTUP\ML-Remote.lnk" "$INSTDIR\ML-Remote.exe" "" "$INSTDIR\ml-remote.ico"
SectionEnd

Section "$(SecFw)" SEC_FW
  nsExec::Exec 'netsh advfirewall firewall delete rule name="ML-Remote"'
  nsExec::Exec 'netsh advfirewall firewall add rule name="ML-Remote" dir=in action=allow program="$INSTDIR\node\node.exe" enable=yes profile=any'
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_MAIN} $(DescMain)
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_DESK} $(DescDesk)
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_AUTO} $(DescAuto)
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_FW}   $(DescFw)
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function StartApp
  ; über den Explorer starten, damit ML-Remote ohne Administratorrechte läuft
  Exec '"$WINDIR\explorer.exe" "$INSTDIR\ML-Remote.exe"'
FunctionEnd

Function ShowReadme
  Exec '"$WINDIR\notepad.exe" "$INSTDIR\LIESMICH.md"'
FunctionEnd

Section "Uninstall"
  !insertmacro StopRunning
  nsExec::Exec 'netsh advfirewall firewall delete rule name="ML-Remote"'
  SetShellVarContext all
  Delete "$DESKTOP\ML-Remote.lnk"
  Delete "$SMSTARTUP\ML-Remote.lnk"
  RMDir /r "$SMPROGRAMS\ML-Remote"
  RMDir /r "$INSTDIR\app"
  RMDir /r "$INSTDIR\node"
  RMDir /r "$INSTDIR\Node-RED"
  Delete "$INSTDIR\ML-Remote.exe"
  Delete "$INSTDIR\ml-remote.ico"
  Delete "$INSTDIR\LIESMICH.md"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKLM "${UNINSTKEY}"
  DeleteRegKey HKLM "Software\${APP}"
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "$(DelData)" /SD IDNO IDNO keep
    RMDir /r "$APPDATA\ML-Remote"
  keep:
SectionEnd
