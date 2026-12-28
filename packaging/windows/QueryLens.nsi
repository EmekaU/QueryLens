; Build with NSIS 3. Required defines: VERSION, PUBLISH_DIR, OUTPUT_FILE, ICON_FILE.
Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "FileFunc.nsh"

!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\QueryLens"
Name "QueryLens"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\QueryLens"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
ShowInstDetails show
ShowUninstDetails show
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1033 "ProductName" "QueryLens"
VIAddVersionKey /LANG=1033 "FileDescription" "QueryLens Windows x64 installer"
VIAddVersionKey /LANG=1033 "FileVersion" "${VERSION}"
VIAddVersionKey /LANG=1033 "LegalCopyright" "QueryLens contributors"

!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "Install QueryLens for your Windows account.$\r$\n$\r$\nThe .NET runtime is included. No separate .NET installation is needed.$\r$\n$\r$\nClose QueryLens before installing or upgrading. Settings and recorded data are preserved."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\App\QueryLens.Desktop.exe"
!define MUI_FINISHPAGE_RUN_UNCHECKED
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; Prevent simultaneous installers/uninstallers from changing the same files.
!macro CheckSetupLock
    System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\QueryLensSetup") p .r0 ?e'
    Pop $1
    ${If} $1 == 183
        MessageBox MB_OK|MB_ICONEXCLAMATION "Another QueryLens installer is already running." /SD IDOK
        Abort
    ${EndIf}
!macroend

; Opening the executable for writing fails while Windows has it loaded.
!macro CheckAppClosed
    IfFileExists "$INSTDIR\App\QueryLens.Desktop.exe" 0 app_closed
    ClearErrors
    FileOpen $0 "$INSTDIR\App\QueryLens.Desktop.exe" a
    ${If} ${Errors}
        MessageBox MB_OK|MB_ICONEXCLAMATION "Close QueryLens before continuing. If it is already closed, check write access to the installation folder." /SD IDOK
        Abort
    ${EndIf}
    FileClose $0
    app_closed:
!macroend

Function .onInit
    ${IfNot} ${AtLeastWin10}
        MessageBox MB_OK|MB_ICONSTOP "QueryLens requires Windows 10 or later." /SD IDOK
        Abort
    ${EndIf}
    ${IfNot} ${RunningX64}
        MessageBox MB_OK|MB_ICONSTOP "This installer requires 64-bit Windows." /SD IDOK
        Abort
    ${EndIf}
    SetShellVarContext current
    SetRegView 64
    !insertmacro CheckSetupLock
FunctionEnd

Function un.onInit
    SetShellVarContext current
    SetRegView 64
    !insertmacro CheckSetupLock
FunctionEnd

Section "QueryLens" SEC_APP
    !insertmacro CheckAppClosed
    SetOutPath "$INSTDIR\App"
    SetOverwrite on
    File /r "${PUBLISH_DIR}/*"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateDirectory "$SMPROGRAMS\QueryLens"
    CreateShortcut "$SMPROGRAMS\QueryLens\QueryLens.lnk" "$INSTDIR\App\QueryLens.Desktop.exe"
    CreateShortcut "$SMPROGRAMS\QueryLens\Uninstall QueryLens.lnk" "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "QueryLens"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "QueryLens"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\App\QueryLens.Desktop.exe"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '$\"$INSTDIR\Uninstall.exe$\" /S'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
    ${GetSize} "$INSTDIR\App" "/S=0K" $0 $1 $2
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
SectionEnd

Section "Uninstall"
    !insertmacro CheckAppClosed
    ; Only the installed payload is removed. Never delete $LOCALAPPDATA\QueryLens.
    SetOutPath "$TEMP"
    ClearErrors
    RMDir /r "$INSTDIR\App"
    ${If} ${Errors}
        MessageBox MB_OK|MB_ICONEXCLAMATION "Some application files could not be removed. Close QueryLens and retry uninstalling." /SD IDOK
        Abort
    ${EndIf}
    Delete "$SMPROGRAMS\QueryLens\QueryLens.lnk"
    Delete "$SMPROGRAMS\QueryLens\Uninstall QueryLens.lnk"
    RMDir "$SMPROGRAMS\QueryLens"
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
SectionEnd
