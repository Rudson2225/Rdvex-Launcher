# Rdvex Launcher

Cross-platform Minecraft modpack launcher.

| Linux | Windows | macOS |
|-------|---------|-------|
| AppImage, .deb | .exe (NSIS) | .dmg |

## Features

- Multi-instance — rode 3+ modpacks simultâneos
- Import `.mrpack` / `.mmcpack`
- Java auto-detection (8, 17, 21)
- Resume de download com ETag
- PID lock — não mata processo de outro launcher
- CLI headless — `rdvex --check-java`, `rdvex --install`, `rdvex --launch`
- Code signing scripts (GPG, signtool, codesign)

## Interface

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshot-instances.png" width="100%" alt="Aba Instâncias">
      <br><sub>Instâncias</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshot-downloads.png" width="100%" alt="Aba Downloads">
      <br><sub>Downloads</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshot-java.png" width="100%" alt="Aba Java">
      <br><sub>Java</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshot-settings.png" width="100%" alt="Aba Configurações">
      <br><sub>Configurações</sub>
    </td>
  </tr>
</table>

Tema dark fixo, com destaque roxo nas ações e verde para jogar.

## Architecture

- .NET 10, Avalonia UI
- DI + adapters por plataforma (Linux/Windows/macOS)
- 630 tests, CI verde (3 SOs + VM test)

## Run

```bash
dotnet run --project apps/launcher/Rdvex.Launcher.Desktop
```
