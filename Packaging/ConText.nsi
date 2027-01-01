Unicode true
Target amd64-unicode
RequestExecutionLevel user
!include "MUI2.nsh"
!include "LogicLib.nsh"
Name "ConText 1.5.0"
OutFile "..\out\ConText-v1.5.0-Setup-win-x64.exe"
InstallDir "$LOCALAPPDATA\Programs\ConText"
InstallDirRegKey HKCU "Software\ConText" "Path"
SetCompressor /SOLID lzma
SetCompressorDictSize 32
VIProductVersion 1.5.0.0
VIAddVersionKey "ProductName" "ConText"
VIAddVersionKey "FileDescription" "Установка ConText x64"
VIAddVersionKey "FileVersion" "1.5.0"
VIAddVersionKey "LegalCopyright" "ConText"
!define MUI_ICON "..\App\Assets\ConText.ico"
!define MUI_UNICON "..\App\Assets\ConText.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_NODESC
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\ConText.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\ConText"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"

!macro CheckOpen
  System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\ConText-v1") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK "Закройте ConText через меню в трее и повторите попытку." /SD IDOK
    Abort
  ${EndIf}
!macroend
Function .onInit
  !insertmacro CheckOpen
FunctionEnd
Function un.onInit
  !insertmacro CheckOpen
FunctionEnd

Section "ConText для Windows x64"
  SectionIn RO
  IfFileExists "$INSTDIR\ConText.exe" 0 safe
  IfFileExists "$INSTDIR\installed.flag" safe 0
  MessageBox MB_OK "Выберите папку без портативной копии ConText." /SD IDOK
  Abort
  safe:
  SetOutPath "$INSTDIR"
  File /r "..\out\ConText Portable\*"
  FileOpen $0 "$INSTDIR\installed.flag" w
  FileClose $0
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "Software\ConText" "Path" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "DisplayName" "ConText"
  WriteRegStr HKCU "${ARP}" "DisplayVersion" "1.5.0"
  WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\ConText.exe"
  WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  CreateShortcut "$SMPROGRAMS\ConText.lnk" "$INSTDIR\ConText.exe"
SectionEnd
Section "Ярлык на рабочем столе"
  CreateShortcut "$DESKTOP\ConText.lnk" "$INSTDIR\ConText.exe"
SectionEnd
Section /o "Запуск при входе в Windows"
  WriteRegStr HKCU "${RUNKEY}" "ConText" '$\"$INSTDIR\ConText.exe$\"'
SectionEnd
Section "Uninstall"
  Delete "$DESKTOP\ConText.lnk"
  Delete "$SMPROGRAMS\ConText.lnk"
  ReadRegStr $0 HKCU "${RUNKEY}" "ConText"
  StrCmp $0 '$\"$INSTDIR\ConText.exe$\"' 0 +2
  DeleteRegValue HKCU "${RUNKEY}" "ConText"
  DeleteRegKey HKCU "${ARP}"
  DeleteRegKey HKCU "Software\ConText"
  !include "..\out\files.nsh"
  Delete "$INSTDIR\installed.flag"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  MessageBox MB_YESNO|MB_DEFBUTTON2|MB_ICONQUESTION "Удалить также библиотеку, настройки и резервные копии в $LOCALAPPDATA\ConText\UserData? Нажмите «Нет», чтобы сохранить их." /SD IDNO IDNO done
  RMDir /r "$LOCALAPPDATA\ConText\UserData"
  done:
SectionEnd
