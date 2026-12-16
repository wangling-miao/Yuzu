; Yuzu per-user installer. Build with tools/build.ps1 and the pinned NSIS.
Unicode true
SetCompressor zlib
!if "${VERSION}" == "0.2.99"
  ; Private upgrade fixture only. The actual package always uses zlib.
  SetCompress off
!endif
CRCCheck force
AllowSkipFiles off
RequestExecutionLevel user
ManifestDPIAware true
ManifestSupportedOS all
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "WordFunc.nsh"
!include "x64.nsh"
!include "${WORK}\payload.nsh"

!define PRODUCT "Yuzu 桌宠"
!define ID "YuzuDesktopPet-3DECE8C9-7BA0-4974-B100-48A5322D7984"
!define ARP "Software\Microsoft\Windows\CurrentVersion\Uninstall\${ID}"
!define LOCATION "$LOCALAPPDATA\Programs\YuzuDesktopPet"
!define LINK "$SMPROGRAMS\Yuzu 桌宠.lnk"

Name "${PRODUCT}"
Caption "安装 Yuzu 桌宠"
UninstallCaption "卸载 Yuzu 桌宠"
OutFile "${OUTPUT}"
InstallDir "${LOCATION}"
ShowInstDetails nevershow
ShowUninstDetails nevershow
BrandingText "Yuzu   ·   ${VERSION}   ·   Windows x64"
VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "${PRODUCT}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=2052 "FileDescription" "Yuzu 桌宠安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "${VERSION}.0"
VIAddVersionKey /LANG=2052 "LegalCopyright" "Yuzu 项目"

!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${WORK}\citrus.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "${WORK}\citrus.bmp"
!define MUI_WELCOMEPAGE_TITLE "安装 Yuzu 桌宠"
!define MUI_WELCOMEPAGE_TEXT "安装到你的 Windows 账户，完成后可从开始菜单打开。$\r$\n$\r$\n安装时不会打开摄像头。首次使用时，你可以选择离线演示，或授权摄像头并下载上半身模型。$\r$\n$\r$\n更新会保留设置和导入的角色。"
; Labels sit on a solid white background. Draw them in the label itself
; so that Windows' standard WM_PRINT also includes the text on page changes.
!include "nsDialogs.nsh"
!define /redef NSD_CreateLabel "nsDialogs::CreateControl ${__NSD_Label_CLASS} ${__NSD_Label_STYLE} 0"
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_HEADER_TEXT "正在安装 Yuzu"
!define MUI_PAGE_HEADER_SUBTEXT "正在准备角色和应用文件"
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "安装完成"
!define MUI_FINISHPAGE_TEXT "在开始菜单中搜索“Yuzu 桌宠”即可打开。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\Yuzu.exe"
!define MUI_FINISHPAGE_RUN_PARAMETERS "--after-install"
!define MUI_FINISHPAGE_RUN_TEXT "现在打开 Yuzu"
!define MUI_FINISHPAGE_BUTTON "完成"
!insertmacro MUI_PAGE_FINISH

!define MUI_WELCOMEPAGE_TITLE "卸载 Yuzu 桌宠"
!define MUI_WELCOMEPAGE_TEXT "将移除应用、内置角色和开始菜单快捷方式。$\r$\n$\r$\n你的设置、已下载的模型和自己导入的角色会保留。"
!insertmacro MUI_UNPAGE_WELCOME
!define MUI_PAGE_HEADER_TEXT "正在卸载 Yuzu"
!define MUI_PAGE_HEADER_SUBTEXT "正在移除应用文件"
!insertmacro MUI_UNPAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "卸载完成"
!define MUI_FINISHPAGE_TEXT "设置、已下载的模型和导入的角色已保留。"
!define MUI_FINISHPAGE_BUTTON "完成"
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "SimpChinese"

Var Txn
Var PreviousVersion
Var LockHandle

!macro Stop reason
  MessageBox MB_OK|MB_ICONEXCLAMATION "${reason}" /SD IDOK
  SetErrorLevel 2
  Abort
!macroend

; No destinations from the command line, registry or a text file. Decline
; junctions or symlinks in the install tree before touching existing data.
!macro SafePath path
  System::Call 'kernel32::GetFileAttributesW(w "${path}") i.r1'
  ${If} $1 != -1
    IntOp $1 $1 & 0x400
    ${If} $1 != 0
      !insertmacro Stop "安装位置包含重定向的文件或文件夹。请检查安装目录后重试。"
    ${EndIf}
  ${EndIf}
!macroend
!macro SafeEntry rel
  !insertmacro SafePath "$INSTDIR\${rel}"
!macroend

!macro Initialize mode
  SetShellVarContext current
  SetRegView 64
  StrCpy $INSTDIR "${LOCATION}"
  ${IfNot} ${IsNativeAMD64}
  ${OrIfNot} ${AtLeastBuild} 19041
    !insertmacro Stop "请在 Windows 10 版本 2004 或更高版本的 x64 电脑上安装。"
  ${EndIf}
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\${ID}.Setup") p.r0 ?e'
  Pop $1
  StrCpy $LockHandle $0
  ${If} $0 == 0
  ${OrIf} $1 == 183
    !insertmacro Stop "另一个安装或卸载窗口正在运行。请先关闭它。"
  ${EndIf}
  !insertmacro SafePath "$LOCALAPPDATA\Programs"
  !insertmacro SafePath "$INSTDIR"
  !insertmacro SafePath "${LINK}"
  !insertmacro EachDirectories SafeEntry
  !insertmacro EachFiles SafeEntry
  ReadRegStr $0 HKCU "${ARP}" "InstallLocation"
  ReadINIStr $2 "$INSTDIR\installation.ini" "Yuzu" "Id"
  ReadINIStr $PreviousVersion "$INSTDIR\installation.ini" "Yuzu" "Version"
  ${If} $0 == "$INSTDIR"
  ${AndIf} $2 == "${ID}"
  ${AndIf} $PreviousVersion != ""
    !if "${mode}" == "install"
      ${VersionCompare} "$PreviousVersion" "${VERSION}" $1
      ${If} $1 == 1
        !insertmacro Stop "已安装更新的版本。请使用最新安装包。"
      ${EndIf}
    !else
      ${If} $PreviousVersion != "${VERSION}"
        !insertmacro Stop "版本已更新。请从 Windows 设置中重新选择卸载。"
      ${EndIf}
    !endif
  ${Else}
    !if "${mode}" == "uninstall"
      !insertmacro Stop "无法确认安装位置。请先用同一版本的安装包修复。"
    !else
      IfFileExists "$INSTDIR\*.*" occupied 0
      IfFileExists "${LINK}" occupied 0
      ClearErrors
      EnumRegValue $1 HKCU "${ARP}" 0
      IfErrors fresh
      occupied:
        !insertmacro Stop "安装位置或快捷方式已被占用。请检查原有文件后重试。"
      fresh:
      StrCpy $PreviousVersion ""
    !endif
  ${EndIf}
  IfFileExists "$INSTDIR\Yuzu.exe" 0 appNotRunning
  System::Call 'kernel32::CreateFileW(w "$INSTDIR\Yuzu.exe", i 0xc0000000, i 0, p 0, i 3, i 0, p 0) p.r0'
  StrCmp $0 -1 0 closeHandle
    !insertmacro Stop "请在托盘中退出 Yuzu，然后重试。"
  closeHandle:
  System::Call 'kernel32::CloseHandle(p r0)'
  appNotRunning:
!macroend

Function .onInit
  !insertmacro Initialize install
FunctionEnd
Function un.onInit
  !insertmacro Initialize uninstall
FunctionEnd

; All changes use the same volume. Keep old files until every replacement is
; in place, never move the user's own files or read a mutable deletion list.
!macro PrepareDir rel
  CreateDirectory "$Txn\old\${rel}"
  CreateDirectory "$INSTDIR\${rel}"
  IfErrors failedStaging
!macroend
!macro Publish rel
  ClearErrors
  ${If} ${FileExists} "$INSTDIR\${rel}"
    Rename "$INSTDIR\${rel}" "$Txn\old\${rel}"
    IfErrors rollBack
  ${EndIf}
  Rename "$Txn\new\${rel}" "$INSTDIR\${rel}"
  IfErrors rollBack
!macroend
!macro Restore rel
  ${IfNot} ${FileExists} "$Txn\new\${rel}"
    Rename "$INSTDIR\${rel}" "$Txn\new\${rel}"
  ${EndIf}
  ${If} ${FileExists} "$Txn\old\${rel}"
    Rename "$Txn\old\${rel}" "$INSTDIR\${rel}"
  ${EndIf}
!macroend
!macro CleanFile rel
  Delete "$Txn\new\${rel}"
  Delete "$Txn\old\${rel}"
!macroend
!macro CleanDir rel
  RMDir "$Txn\new\${rel}"
  RMDir "$Txn\old\${rel}"
!macroend
!macro RemoveFile rel
  ${If} ${FileExists} "$INSTDIR\${rel}"
    ClearErrors
    Delete "$INSTDIR\${rel}"
    IfErrors removeFailed
  ${EndIf}
!macroend
!macro RemoveDir rel
  RMDir "$INSTDIR\${rel}"
!macroend

Function ClearStage
  SetOutPath "$TEMP"
  !insertmacro EachFiles CleanFile
  !insertmacro EachDeepestFirst CleanDir
  RMDir "$Txn\new"
  RMDir "$Txn\old"
  RMDir "$Txn"
FunctionEnd

Section
  ClearErrors
  CreateDirectory "$INSTDIR"
  IfErrors noAccess
  GetTempFileName $Txn "$INSTDIR"
  IfErrors noAccess
  Delete "$Txn"
  CreateDirectory "$Txn\old"
  CreateDirectory "$Txn\new"
  IfErrors noAccess
  !insertmacro EachDirectories PrepareDir
  SetOverwrite on
  !insertmacro StageFiles
  IfErrors failedStaging
  WriteUninstaller "$Txn\new\Uninstall.exe"
  WriteINIStr "$Txn\new\installation.ini" "Yuzu" "Id" "${ID}"
  WriteINIStr "$Txn\new\installation.ini" "Yuzu" "Version" "${VERSION}"
  IfErrors failedStaging
  ; WritePrivateProfileString(NULL,NULL,NULL,...) can return zero for a
  ; successful cache flush. Check the actual staged contents instead.
  ReadINIStr $0 "$Txn\new\installation.ini" "Yuzu" "Id"
  ReadINIStr $1 "$Txn\new\installation.ini" "Yuzu" "Version"
  IfErrors failedStaging
  StrCmp $0 "${ID}" 0 failedStaging
  StrCmp $1 "${VERSION}" 0 failedStaging
  !insertmacro EachFiles Publish
  SetOutPath "$INSTDIR"
  ClearErrors
  CreateDirectory "$SMPROGRAMS"
  CreateShortcut "${LINK}" "$INSTDIR\Yuzu.exe" "" "$INSTDIR\Yuzu.exe" 0
  WriteRegStr HKCU "${ARP}" "DisplayName" "${PRODUCT}"
  WriteRegStr HKCU "${ARP}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${ARP}" "Publisher" "Yuzu 项目"
  WriteRegStr HKCU "${ARP}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${ARP}" "DisplayIcon" '"$INSTDIR\Yuzu.exe",0'
  WriteRegStr HKCU "${ARP}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${ARP}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${ARP}" "NoModify" 1
  WriteRegDWORD HKCU "${ARP}" "NoRepair" 1
  WriteRegDWORD HKCU "${ARP}" "EstimatedSize" ${PAYLOAD_KB}
  IfErrors failedRegistration
  Call ClearStage
  SetOutPath "$INSTDIR"
  SetErrorLevel 0
  Goto done
  failedRegistration:
    ${If} $PreviousVersion == ""
      Delete "${LINK}"
      DeleteRegKey HKCU "${ARP}"
    ${Else}
      WriteRegStr HKCU "${ARP}" "DisplayVersion" "$PreviousVersion"
    ${EndIf}
  rollBack:
    ClearErrors
    !insertmacro EachFiles Restore
    IfErrors recovery
  failedStaging:
    Call ClearStage
    !insertmacro EachDeepestFirst RemoveDir
    RMDir "$INSTDIR"
  noAccess:
    !insertmacro Stop "安装失败。请退出 Yuzu，检查磁盘空间和文件夹权限后重试。"
  recovery:
    !insertmacro Stop "安装中断。请保留 $Txn 中的备份，再检查安装目录。"
  done:
SectionEnd

Section "Uninstall"
  SetOutPath "$TEMP"
  !insertmacro EachFiles RemoveFile
  ClearErrors
  Delete "${LINK}"
  DeleteRegKey HKCU "${ARP}"
  IfErrors removeFailed
  !insertmacro EachDeepestFirst RemoveDir
  RMDir "$INSTDIR"
  SetErrorLevel 0
  Goto uninstalled
  removeFailed:
    !insertmacro Stop "有文件无法移除。请退出 Yuzu 后重试。"
  uninstalled:
SectionEnd
