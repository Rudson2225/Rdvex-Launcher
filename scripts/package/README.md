# Empacotamento do Rdvex Launcher

Os scripts partem de um diretório de publish self-contained (`artifacts/<rid>`).
A versão vem de `VERSION` (env), senão `<Version>` do `Directory.Build.props`,
senão `0.1.0` (`scripts/package/common.sh` imprime o valor resolvido).

```bash
dotnet publish apps/launcher/Rdvex.Launcher.Desktop/Rdvex.Launcher.Desktop.csproj \
  -c Release -r linux-x64 --self-contained true -o artifacts/linux-x64
```

## Linux

```bash
scripts/package/linux-appimage.sh artifacts/linux-x64 artifacts
scripts/package/linux-deb.sh       artifacts/linux-x64 artifacts
```

- AppImage: `Rdvex-Launcher-<versao>-linux-x64.AppImage`. Baixa o `appimagetool`
  para `/tmp` se não estiver no PATH e usa `--appimage-extract-and-run`
  (runner sem FUSE).
- .deb: `Rdvex-Launcher-<versao>-linux-amd64.deb`, instalado em
  `/opt/rdvex-launcher` com symlink `/usr/bin/rdvex-launcher`.
  Inspecione com `dpkg-deb -I <deb>` e `dpkg-deb -c <deb>`.
- Os dois levam o diretório de publish inteiro (o `PublishSingleFile` não embute
  as libs nativas) e copiam `appsettings.json` do projeto quando o publish não
  traz um.

## Windows

```powershell
makensis /DVERSION=0.1.0 /DPUBLISH_DIR=artifacts\win-x64 /DOUTPUT_DIR=artifacts scripts\package\windows-nsis.nsi
```

Gera `artifacts\Rdvex-Launcher-<versao>-win-x64-Setup.exe` (instala em
`%LOCALAPPDATA%\Rdvex Launcher`, sem exigir admin). Os `/D...` são opcionais;
sem eles o script usa `artifacts\win-x64` e `artifacts` na raiz do repositório.
`VERSION` também pode vir do ambiente no CI. O instalador leva o diretório de
publish inteiro e copia `appsettings.json` do projeto se o publish não tiver um.

## macOS

Só roda no macOS (`sips`, `iconutil`, `hdiutil`):

```bash
scripts/package/macos-dmg.sh artifacts/osx-arm64 artifacts
```

Gera `Rdvex-Launcher-<versao>-osx-arm64.dmg` com `Rdvex Launcher.app`
(identificador `com.rdvex.launcher`, mínimo macOS 11, assinatura ad-hoc). O
`.icns` é derivado de `Assets/icon.png`; o bundle leva o diretório de publish
inteiro.

## CI

O job `publish` usa matriz `rid`/`os`/`arch`: cada RID é publicado no runner do
seu sistema e empacotado pelo script correspondente. O artifact
`rdvex-launcher-<rid>` contém o diretório de publish e o instalador final.
Nada é assinado: Windows SmartScreen e Gatekeeper do macOS vão avisar.
