Unicode true
Target amd64-unicode
RequestExecutionLevel user
Name "ConText 2.1.0"
OutFile "..\out\ConText-2.1.0-Setup.exe"
Icon "..\App\Assets\ConText.ico"
UninstallIcon "..\App\Assets\ConText.ico"
SetCompressor /SOLID lzma
SetCompressorDictSize 32
CRCCheck force
SilentInstall silent
SilentUnInstall silent
VIProductVersion 2.1.0.0
VIAddVersionKey "ProductName" "ConText"
VIAddVersionKey "FileDescription" "Установка ConText 2.1.0 x64"
VIAddVersionKey "FileVersion" "2.1.0"
VIAddVersionKey "LegalCopyright" "ConText"
LoadLanguageFile "${NSISDIR}\Contrib\Language files\Russian.nlf"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\ConText"
!define RUNKEY "Software\Microsoft\Windows\CurrentVersion\Run"


; Only the private extracted WPF process handles interactive setup.
Section
  SetErrorLevel 1
  InitPluginsDir
  SetOutPath "$PLUGINSDIR\package"
  File /r "..\out\ConText Portable\*"
  WriteUninstaller "$PLUGINSDIR\package\Uninstall.exe"
  IfErrors failed
  ExecWait '"$PLUGINSDIR\package\ConText.exe" --setup' $0
  IfErrors failed
  StrCmp $0 10 register
  StrCmp $0 11 register done
  register:
  ReadINIStr $INSTDIR "$PLUGINSDIR\package\options.ini" "Setup" "Path"
  ReadINIStr $1 "$PLUGINSDIR\package\options.ini" "Setup" "Desktop"
  ReadINIStr $2 "$PLUGINSDIR\package\options.ini" "Setup" "Start"
  IfErrors failed
  IfFileExists "$INSTDIR\installed.flag" 0 failed
  SetOutPath "$INSTDIR"
  WriteRegStr HKCU "Software\ConText" "Path" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "DisplayName" "ConText"
  WriteRegStr HKCU "${ARP}" "DisplayVersion" "2.1.0"
  WriteRegStr HKCU "${ARP}" "DisplayIcon" "$INSTDIR\ConText.exe"
  WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegDWORD HKCU "${ARP}" "NoModify" 1
  WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
  IfErrors failed
  CreateShortcut "$SMPROGRAMS\ConText.lnk" "$INSTDIR\ConText.exe"
  StrCmp $1 1 desktop
  ReadRegStr $3 HKCU "Software\ConText" "DesktopLink"
  StrCmp $3 1 0 startup
  Delete "$DESKTOP\ConText.lnk"
  Goto startup
  desktop:
  CreateShortcut "$DESKTOP\ConText.lnk" "$INSTDIR\ConText.exe"
  startup:
  WriteRegStr HKCU "Software\ConText" "DesktopLink" "$1"
  StrCmp $2 1 enable
  ReadRegStr $3 HKCU "${RUNKEY}" "ConText"
  StrCmp $3 '$\"$INSTDIR\ConText.exe$\"' 0 finish
  DeleteRegValue HKCU "${RUNKEY}" "ConText"
  Goto finish
  enable:
  WriteRegStr HKCU "${RUNKEY}" "ConText" '$\"$INSTDIR\ConText.exe$\"'
  finish:
  SetErrorLevel 0
  StrCmp $0 11 0 done
  Exec '"$INSTDIR\ConText.exe"'
  Goto done
  failed:
  MessageBox MB_OK|MB_ICONSTOP "Не удалось завершить установку ConText. Проверьте права записи и свободное место." /SD IDOK
  done:
SectionEnd

Section "Uninstall"
  SetErrorLevel 1
  ReadRegStr $0 HKCU "Software\ConText" "Path"
  StrCmp $0 "$INSTDIR" 0 failed
  IfFileExists "$INSTDIR\installed.flag" 0 failed
  ExecWait '"$INSTDIR\ConText.exe" --remove' $0
  IfErrors failed
  StrCmp $0 10 uninstall
  StrCmp $0 11 uninstall done
  uninstall:
  System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\ConText-v1") p.r3'
  StrCmp $3 0 ready
  System::Call 'kernel32::CloseHandle(p r3)'
  Goto failed
  ready:
  ReadRegStr $3 HKCU "Software\ConText" "DesktopLink"
  StrCmp $3 1 0 +2
  Delete "$DESKTOP\ConText.lnk"
  Delete "$SMPROGRAMS\ConText.lnk"
  ReadRegStr $3 HKCU "${RUNKEY}" "ConText"
  StrCmp $3 '$\"$INSTDIR\ConText.exe$\"' 0 +2
  DeleteRegValue HKCU "${RUNKEY}" "ConText"
  ClearErrors
  !include "..\out\files.nsh"
  IfFileExists "$INSTDIR\ConText.exe" failed
  DeleteRegKey HKCU "${ARP}"
  DeleteRegValue HKCU "Software\ConText" "DesktopLink"
  DeleteRegValue HKCU "Software\ConText" "Path"
  DeleteRegKey /ifempty HKCU "Software\ConText"
  Delete "$INSTDIR\installed.flag"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  StrCmp $0 11 0 finish
  RMDir /r "$LOCALAPPDATA\ConText\UserData"
  finish:
  SetErrorLevel 0
  Goto done
  failed:
  MessageBox MB_OK|MB_ICONSTOP "Не удалось удалить программу. Закройте ConText через меню в трее и проверьте папку установки." /SD IDOK
  done:
SectionEnd
