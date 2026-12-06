; Instalador NSIS 3 do Rdvex Launcher (win-x64).
; Uso: makensis /DVERSION=0.1.0 /DPUBLISH_DIR=artifacts\win-x64 /DOUTPUT_DIR=artifacts scripts\package\windows-nsis.nsi
Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"

!ifndef VERSION
  !define VERSION "0.1.0"
!endif

; O NSIS resolve caminhos relativos a partir do diretorio deste script, nao do
; diretorio de onde o makensis foi chamado (nem sempre a raiz do repo). Por isso
; os defaults sobem dois niveis daqui (scripts\package\..\..) e o CI passa
; PUBLISH_DIR/OUTPUT_DIR absolutos via /D.
!ifndef PUBLISH_DIR
  !define PUBLISH_DIR "..\..\artifacts\win-x64"
!endif
!ifndef OUTPUT_DIR
  !define OUTPUT_DIR "..\..\artifacts"
!endif
!ifndef ICON_PATH
  !define ICON_PATH "..\..\apps\launcher\Rdvex.Launcher.Desktop\Assets\icon.ico"
!endif
!if /FileExists "${ICON_PATH}"
!else
  !error "nao encontrado: ${ICON_PATH}"
!endif

Name "Rdvex Launcher"
OutFile "${OUTPUT_DIR}\Rdvex-Launcher-${VERSION}-win-x64-Setup.exe"
InstallDir "$LOCALAPPDATA\Rdvex Launcher"
InstallDirRegKey HKCU "Software\Rdvex\Launcher" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma

!define MUI_ABORTWARNING
!define MUI_ICON "${ICON_PATH}"
!define MUI_UNICON "${ICON_PATH}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "PortugueseBR"

!if /FileExists "${PUBLISH_DIR}\Rdvex.Launcher.Desktop.exe"
!else
  !error "nao encontrado: ${PUBLISH_DIR}\Rdvex.Launcher.Desktop.exe (publique com -r win-x64 -o artifacts/win-x64)"
!endif

; O SDK nao copia appsettings.json para o publish; cai para o arquivo do projeto.
!if /FileExists "${PUBLISH_DIR}\appsettings.json"
  !define APPSETTINGS "${PUBLISH_DIR}\appsettings.json"
!else
  !define APPSETTINGS "..\..\apps\launcher\Rdvex.Launcher.Desktop\appsettings.json"
!endif
!if /FileExists "${APPSETTINGS}"
!else
  !error "nao encontrado: ${APPSETTINGS}"
!endif

Section "Rdvex Launcher" SecMain
  ; Upgrade limpa a instalacao anterior para nao misturar DLLs antigas. So age
  ; quando o diretorio realmente contem a instalacao, para nao apagar uma pasta
  ; qualquer escolhida no assistente. Dados do usuario (%APPDATA%\RdvexLauncher)
  ; ficam fora de $INSTDIR e nao sao tocados.
  ${If} ${FileExists} "$INSTDIR\Rdvex.Launcher.Desktop.exe"
  ${OrIf} ${FileExists} "$INSTDIR\Uninstall.exe"
    RMDir /r "$INSTDIR"
  ${EndIf}
  SetOutPath "$INSTDIR"
  ; PublishSingleFile nao embute as libs nativas (Skia, HarfBuzz...): o
  ; instalador leva o diretorio de publish inteiro.
  File /r "${PUBLISH_DIR}\*.*"
  ; So inclui o appsettings do projeto quando o publish nao trouxe um.
  !if /FileExists "${PUBLISH_DIR}\appsettings.json"
  !else
    File "${APPSETTINGS}"
  !endif
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateShortcut "$SMPROGRAMS\Rdvex Launcher.lnk" "$INSTDIR\Rdvex.Launcher.Desktop.exe" "" "$INSTDIR\Rdvex.Launcher.Desktop.exe" 0

  WriteRegStr HKCU "Software\Rdvex\Launcher" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "DisplayName" "Rdvex Launcher"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "Publisher" "Rdvex"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "DisplayIcon" "$INSTDIR\Rdvex.Launcher.Desktop.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher" "NoRepair" 1
SectionEnd

Section "Uninstall"
  ; Aborta se o launcher estiver aberto: apagar atalho/registro e deixar
  ; arquivos presos quebraria a remocao.
  ; /FO CSV /NH imprime uma linha comecando com aspas apenas quando o processo
  ; existe; a mensagem de "nenhuma tarefa" nunca comeca com aspas.
  ; shortcut: checagem sem plugin; se precisar de robustez, use um plugin de
  ; processos ou FindWindow.
  nsExec::ExecToStack 'tasklist /FI "IMAGENAME eq Rdvex.Launcher.Desktop.exe" /FO CSV /NH'
  Pop $0 ; codigo de retorno
  Pop $1 ; saida
  StrCpy $2 $1 1
  StrCmp $2 '"' 0 nao_rodando
    MessageBox MB_ICONSTOP|MB_OK "Feche o Rdvex Launcher antes de desinstalar."
    Abort
  nao_rodando:

  ; Sai do diretório antes de removê-lo; o uninstaller roda de uma cópia em $TEMP.
  SetOutPath "$TEMP"
  RMDir /r "$INSTDIR"
  Delete "$SMPROGRAMS\Rdvex Launcher.lnk"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdvexLauncher"
  DeleteRegKey HKCU "Software\Rdvex\Launcher"
SectionEnd
