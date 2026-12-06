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

## Architecture

- .NET 8, Avalonia UI
- DI + adapters por plataforma (Linux/Windows/macOS)
- 616 tests, CI verde (3 SOs + VM test)

## Run

```bash
dotnet run --project apps/launcher/Rdvex.Launcher.Desktop   
