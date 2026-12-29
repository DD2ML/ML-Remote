Unicode True
!include "MUI2.nsh"
!include "x64.nsh"
!define APP "ML-Remote Link"
!define VERSION "1.2.0"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\ML-Remote Link"
Name "${APP} ${VERSION}"
OutFile "ML-Remote-Link-Setup-${VERSION}.exe"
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
VIAddVersionKey /LANG=0 "CompanyName" "DD2ML"
VIAddVersionKey /LANG=0 "LegalCopyright" "DD2ML"
!define MUI_ICON "src\ml-remote.ico"
!define MUI_UNICON "src\ml-remote.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION StartApp
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "German"
!insertmacro MUI_LANGUAGE "English"
LangString SMain ${LANG_GERMAN} "ML-Remote Link (erforderlich)"
LangString SMain ${LANG_ENGLISH} "ML-Remote Link (required)"
LangString SAuto ${LANG_GERMAN} "Autostart bei der Anmeldung"
LangString SAuto ${LANG_ENGLISH} "Start at logon"
LangString Readme ${LANG_GERMAN} "Anleitung"
LangString Readme ${LANG_ENGLISH} "Manual"
LangString Uninst ${LANG_GERMAN} "ML-Remote Link deinstallieren"
LangString Uninst ${LANG_ENGLISH} "Uninstall ML-Remote Link"
Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "ML-Remote Link benötigt 64-Bit-Windows / requires 64-bit Windows."
    Abort
  ${EndIf}
  SetRegView 64
FunctionEnd
Function un.onInit
  SetRegView 64
FunctionEnd
Section "!$(SMain)" S1
  SectionIn RO
  nsExec::Exec 'taskkill /IM ML-Remote-Link.exe /F'
  Sleep 800
  SetOutPath "$INSTDIR"
  File "ML-Remote-Link.exe"
  File "LIESMICH.txt"
  File "Opus-Lizenz.txt"
  ; Radio im Netz bereitstellen: Maestro/AetherSDR müssen diesen PC erreichen
  nsExec::Exec 'netsh advfirewall firewall delete rule name="ML-Remote Link"'
  nsExec::Exec 'netsh advfirewall firewall add rule name="ML-Remote Link" dir=in action=allow program="$INSTDIR\ML-Remote-Link.exe" enable=yes profile=private,domain'
  SetShellVarContext all
  Delete "$SMSTARTUP\ML-Remote Link.lnk"
  CreateDirectory "$SMPROGRAMS\ML-Remote Link"
  CreateShortcut "$SMPROGRAMS\ML-Remote Link\ML-Remote Link.lnk" "$INSTDIR\ML-Remote-Link.exe"
  CreateShortcut "$SMPROGRAMS\ML-Remote Link\$(Readme).lnk" "$WINDIR\notepad.exe" '"$INSTDIR\LIESMICH.txt"'
  CreateShortcut "$SMPROGRAMS\ML-Remote Link\$(Uninst).lnk" "$INSTDIR\Uninstall.exe"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "Software\${APP}" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayName" "${APP}"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTKEY}" "Publisher" "DD2ML"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\ML-Remote-Link.exe"
  WriteRegStr HKLM "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoRepair" 1
SectionEnd
Section /o "$(SAuto)" S2
  SetShellVarContext all
  CreateShortcut "$SMSTARTUP\ML-Remote Link.lnk" "$INSTDIR\ML-Remote-Link.exe" "--tray"
SectionEnd
Function StartApp
  Exec '"$WINDIR\explorer.exe" "$INSTDIR\ML-Remote-Link.exe"'
FunctionEnd
Section "Uninstall"
  nsExec::Exec 'taskkill /IM ML-Remote-Link.exe /F'
  Sleep 800
  SetShellVarContext all
  Delete "$SMSTARTUP\ML-Remote Link.lnk"
  RMDir /r "$SMPROGRAMS\ML-Remote Link"
  Delete "$INSTDIR\ML-Remote-Link.exe"
  Delete "$INSTDIR\LIESMICH.txt"
  Delete "$INSTDIR\Opus-Lizenz.txt"
  nsExec::Exec 'netsh advfirewall firewall delete rule name="ML-Remote Link"'
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKLM "${UNINSTKEY}"
  DeleteRegKey HKLM "Software\${APP}"
SectionEnd
