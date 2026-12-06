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
  `/opt/rdvex-launcher` com symlinks `/usr/bin/rdvex-launcher` e `/usr/bin/rdvex`
  (CLI headless), ambos para o mesmo binário.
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
`rdvex-launcher-<rid>` contém o diretório de publish e o instalador final (e as
assinaturas, quando geradas).
Sem os secrets abaixo nada é assinado: Windows SmartScreen e Gatekeeper do macOS
vão avisar, e o job continua verde.

## Code signing

O CI assina quando os secrets existem e **pula com
`::warning::Code signing skipped: ...`** quando o secret de gatilho não existe
(PRs de fork, por exemplo); jobs não quebram por secret ausente. Secrets
binários vão em base64 de uma linha (`base64 -w0 arquivo`).

| OS | Gatilho | Demais secrets | O que é assinado |
|----|---------|----------------|------------------|
| Linux | `GPG_PRIVATE_KEY` | `GPG_PASSPHRASE` (só se a chave tiver senha) | AppImage → `.AppImage.asc`; `.deb` → assinatura embutida com `dpkg-sig` ou `.deb.asc` |
| Windows | `WINDOWS_CERT_P12` | `WINDOWS_CERT_PASSWORD` | `Rdvex-Launcher-*-Setup.exe` e o `Rdvex.Launcher.Desktop.exe` do publish |
| macOS | `APPLE_CERT_P12` | `APPLE_CERT_PASSWORD`, `APPLE_ID`, `APPLE_APP_PASSWORD`, `APPLE_TEAM_ID` | `.app` no DMG (Developer ID + hardened runtime); DMG notarizado com ticket grampeado |

### Linux (GPG)

```bash
gpg --quick-generate-key "Rdvex Packaging <rudson159paulo@gmail.com>" ed25519 sign 2y
fpr=$(gpg --with-colons --list-secret-keys | awk -F: '/^fpr:/{print $10; exit}')
gpg --armor --export-secret-keys "$fpr" | base64 -w0   # vira GPG_PRIVATE_KEY
```

`sign-linux.sh` importa a chave num `GNUPGHOME` temporário (o keyring do runner
não é tocado) e usa `gpg --detach-sign --armor`. No `.deb` prefere
`dpkg-sig --sign builder`; `dpkg-sig` é legado, saiu dos repositórios recentes
(Ubuntu 26.04 não o tem) e pode falhar com gpg2 — nesses casos resta o
`.deb.asc`.

Limitação: **apt não valida `.deb.asc`**. Assinatura que o `dpkg-sig --verify`
reconhece exige a assinatura embutida (o CI instala `dpkg-sig` como best-effort).
`debsign`/`apt-key` não assinam um `.deb` solto: `debsign` assina o par
`.changes`/`.dsc` de um repositório, não o pacote.

Verificação local:

```bash
gpg --verify Rdvex-Launcher-<versao>-linux-x64.AppImage.asc Rdvex-Launcher-<versao>-linux-x64.AppImage
dpkg-sig --verify Rdvex-Launcher-<versao>-linux-amd64.deb   # se a assinatura foi embutida
```

### Windows (Authenticode)

Exporte o certificado (OV/EV) com a cadeia como `.p12` e converta:

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("certificado.p12"))  # WINDOWS_CERT_P12
```

`sign-windows.ps1` grava o p12 num temporário (apagado no `finally`) e chama
`signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256`.
Verificação: `signtool verify /pa <exe>`.

Limitação: o `Rdvex.Launcher.Desktop.exe` embutido no `Setup.exe` pelo NSIS é
copiado antes da assinatura e continua sem assinatura; quem é avaliado pelo
SmartScreen é o `Setup.exe`, que é o artefato distribuído.

Pendente: reputação do SmartScreen não vem só da assinatura (OV ganha com
downloads, EV é imediata) e o certificado real precisa ser validado no runner.

### macOS (Developer ID + notarização)

```bash
base64 -i certificado.p12 | tr -d '\n'   # APPLE_CERT_P12 (macOS)
```

`APPLE_APP_PASSWORD` é uma senha de app do Apple ID (não a senha da conta) e
`APPLE_TEAM_ID` é o Team ID de 10 caracteres do portal.

`sign-macos.sh` monta o DMG somente leitura, copia o `.app`, assina com
`codesign --force --deep --options runtime --sign "Developer ID Application"`,
recria o DMG, roda `xcrun notarytool submit --wait` e `xcrun stapler staple`.
Verificação: `codesign --verify --deep --strict "Rdvex Launcher.app"`,
`spctl -a -vv` e `xcrun stapler validate <dmg>`.

Pendente: sem conta Apple Developer paga não há como exercitar certificado nem
notarização. O `.app` é .NET self-contained e o hardened runtime pode exigir
entitlements de JIT (`com.apple.security.cs.allow-jit`); se o app assinado não
abrir, adicione `--entitlements`. A assinatura ad-hoc de `macos-dmg.sh` é
substituída pela Developer ID quando há secret.
