Unicode true
!include "MUI2.nsh"
!include "x64.nsh"

Name "TPGC"
OutFile "$%TPGC_SETUP_EXE%"
InstallDir "$LOCALAPPDATA\Programs\TPGC"
RequestExecutionLevel user

!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\TPGC"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Section "TPGC" SEC_APP
  SectionIn RO
  SetShellVarContext current
  SetOutPath "$INSTDIR\app"
  ; Meter profiles that were renamed; an upgrade would leave the old files in the list.
  Delete "$INSTDIR\app\argyll\ccss\LG_C6_(WRGB_OLED)_-_X-Rite_ColorChecker_Studio_10nm.ccss"
  Delete "$INSTDIR\app\argyll\ccss\LG_G6_(WRGB_OLED)_-_X-Rite_i1_Pro_2_3nm.ccss"
  Delete "$INSTDIR\app\argyll\ccss\LG_B6_(WRGB_OLED)_-_JETI_1501_45nm.ccss"
  Delete "$INSTDIR\app\argyll\ccss\LG_55G6_(WRGB_OLED)_-_Colorimetry_Research_CR-250_4nm.ccss"
  Delete "$INSTDIR\app\argyll\ccss\LG_65G6_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss"
  Delete "$INSTDIR\app\argyll\ccss\LG_77G6_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss"
  Delete "$INSTDIR\app\argyll\ccss\LG_83G6_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss"
  Delete "$INSTDIR\app\argyll\ccss\LG_77C6H_(Primary_RGB_Tandem_WRGB_OLED_20)_-_Colorimetry_Research_CR-300_2nm.ccss"
  File /r "$%TPGC_SETUP_PAYLOAD%/*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\TPGC"
  CreateShortcut "$SMPROGRAMS\TPGC\TPGC.lnk" "$INSTDIR\app\Tpgc.App.exe"
  SetOutPath "$INSTDIR\app\patchgen"
  CreateShortcut "$SMPROGRAMS\TPGC\TPGC Pattern Generator.lnk" "$INSTDIR\app\patchgen\PGeneratorPlusPatchCompanion.exe"
  CreateShortcut "$SMPROGRAMS\TPGC\TPGC ICC Profile Loader.lnk" "$INSTDIR\app\patchgen\PGenProfileLoader.exe"
  SetOutPath "$INSTDIR\app\argyll\usb"
  CreateShortcut "$SMPROGRAMS\TPGC\Install Argyll USB Drivers.lnk" "$INSTDIR\app\argyll\usb\ArgyllCMS_install_USB.exe"

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "TPGC"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "$%TPGC_SETUP_VERSION%"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "TPGC"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\app\Tpgc.App.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Section "TPGC Companion" SEC_COMPANION
  SetShellVarContext current
  SetOutPath "$INSTDIR\app"
  CreateShortcut "$SMPROGRAMS\TPGC\TPGC Companion.lnk" "$INSTDIR\app\Tpgc.App.exe" "--companion"
SectionEnd

Section "Argyll USB instrument drivers" ArgyllDrivers
  SetOutPath "$INSTDIR\app\argyll\usb"
  ClearErrors
  ExecShellWait "runas" "$INSTDIR\app\argyll\usb\ArgyllCMS_install_USB.exe"
  IfErrors 0 driver_dialog_done
  MessageBox MB_ICONINFORMATION "Argyll USB driver setup could not start or was cancelled. You can run it later from Start > TPGC > Install Argyll USB Drivers."
  Goto drivers_done
driver_dialog_done:
  DetailPrint "After Argyll driver setup finishes, reconnect your USB instrument and scan for meters in TPGC."
drivers_done:
SectionEnd

Function .onInit
  ${IfNot} ${IsNativeAMD64}
    MessageBox MB_ICONSTOP "This TPGC installer requires x64 Windows."
    Abort
  ${EndIf}
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\TPGC"
  ; Silent installs must not wait for a desktop UAC prompt.
  IfSilent 0 +2
  SectionSetFlags ${ArgyllDrivers} 0
FunctionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_APP} "Install TPGC and its calibration tools for this Windows user."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_COMPANION} "Add TPGC Companion to the Start menu, so this computer can show the patches of TPGC running on another computer."
  !insertmacro MUI_DESCRIPTION_TEXT ${ArgyllDrivers} "Install the USB drivers used by instruments such as the EFI ES-2000 and i1Pro 2. Windows asks for administrator approval. USB HID meters such as the i1Display Pro already use Windows' built-in driver."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function un.onInit
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\TPGC"
FunctionEnd

Section "Uninstall"
  SetShellVarContext current
  Delete "$SMPROGRAMS\TPGC\TPGC.lnk"
  Delete "$SMPROGRAMS\TPGC\TPGC Companion.lnk"
  Delete "$SMPROGRAMS\TPGC\TPGC Pattern Generator.lnk"
  Delete "$SMPROGRAMS\TPGC\TPGC ICC Profile Loader.lnk"
  Delete "$SMPROGRAMS\TPGC\Install Argyll USB Drivers.lnk"
  RMDir "$SMPROGRAMS\TPGC"
  RMDir /r "$INSTDIR\app"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
